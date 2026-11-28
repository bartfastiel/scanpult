namespace Scanpult.Core;

public sealed record PipelineResult(bool Ok, string? Message, int Pages, int Total, IReadOnlyList<int> BlankPages, int WithoutText = 0);

public sealed record OcrWord(string Text, double X, double Y, double W, double H);

/// <summary>
/// One OCR session per document. Pages are handed over while the scanner is still feeding and processed in parallel:
/// blank check, orientation, document look, Tesseract → single-page searchable PDF. At the end the pages are merged.
/// Every step has its own time limit; a failed page is kept without text instead of losing the document.
/// </summary>
public sealed class OcrSession : IDisposable
{
    public static int Workers { get; } = Math.Max(1, Math.Min(3, Environment.ProcessorCount - 1));

    private readonly Settings _settings;
    private readonly string _dir = Path.Combine(AppPaths.WorkDir, "ocr-" + Guid.NewGuid().ToString("N"));
    private readonly SemaphoreSlim _gate = new(Workers);
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<int, Task<string?>> _pages = [];
    private readonly List<int> _blanks = [];
    private readonly HashSet<int> _failed = [];
    private readonly object _lock = new();

    /// <summary>(page number, blank)</summary>
    public event Action<int, bool>? PageChecked;

    /// <summary>page number whose text has been recognized (or that was saved without text)</summary>
    public event Action<int>? PageRecognized;

    public OcrSession(Settings settings)
    {
        _settings = settings;
        if (settings.OcrLanguages != "none" && !Tesseract.Available)
            throw new InvalidOperationException("Die Texterkennung (Tesseract) fehlt.");
        Directory.CreateDirectory(_dir);
        EventLog.Write("ocr.start", new { lang = settings.OcrLanguages, workers = Workers });
    }

    public void AddPage(int number, string path, bool force = false)
    {
        var task = Task.Run(() => ProcessPageAsync(number, path, force, _cts.Token));
        lock (_lock) _pages[number] = task;
    }

    public void DropPage(int number)
    {
        lock (_lock) _pages.Remove(number);
    }

    private async Task<string?> ProcessPageAsync(int number, string image, bool force, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var blank = !force && _settings.RemoveBlankPages && ImageCheck.IsBlank(image);
            if (blank) lock (_lock) _blanks.Add(number);
            PageChecked?.Invoke(number, blank);
            if (blank) return null;

            var lang = _settings.OcrLanguages;
            var prepared = Path.Combine(_dir, $"page_{number:000}.jpg");
            var dpi = _settings.Dpi;
            // a sheet that went in upside down (or sideways) is turned upright first
            var rotate = lang == "none" ? 0 : await Tesseract.DetectRotationAsync(image, ct);
            if (_settings.Enhance) ImageTools.Enhance(image, prepared, rotate);
            else ImageTools.RotateCopy(image, prepared, rotate);

            var pdf = Path.Combine(_dir, $"page_{number:000}.pdf");
            if (lang == "none")
            {
                PdfTools.ImagePage(prepared, pdf, dpi);
            }
            else
            {
                try
                {
                    await Tesseract.OcrToPdfAsync(prepared, lang, dpi, pdf, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    // keep the page (image only); the app says "ohne Text"
                    EventLog.Write("ocr.page-failed", new { number, ex.Message });
                    lock (_lock) _failed.Add(number);
                    PdfTools.ImagePage(prepared, pdf, dpi);
                }
            }
            PageRecognized?.Invoke(number);
            return pdf;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PipelineResult> FinishAsync(string outPdf, CancellationToken ct)
    {
        KeyValuePair<int, Task<string?>>[] pages;
        lock (_lock) pages = _pages.OrderBy(p => p.Key).ToArray();
        List<int> Blanks() { lock (_lock) return [.. _blanks.Order()]; }
        try
        {
            await Task.WhenAll(pages.Select(p => p.Value)).WaitAsync(TimeSpan.FromMinutes(10), ct);
            var parts = pages.Select(p => p.Value.Result).Where(p => p is not null).Cast<string>().ToList();
            PipelineResult result;
            if (parts.Count == 0)
            {
                result = new PipelineResult(false, "allblank", 0, pages.Length, Blanks());
            }
            else
            {
                PdfTools.Merge(parts, outPdf);
                int failed;
                lock (_lock) failed = _failed.Count;
                result = new PipelineResult(true, null, parts.Count, pages.Length, Blanks(), failed);
            }
            EventLog.Write("ocr.end", result);
            return result;
        }
        catch (Exception ex)
        {
            _cts.Cancel();
            var r = new PipelineResult(false, ex is TimeoutException ? "Texterkennung hängt und wurde beendet" : ex.Message, 0, pages.Length, Blanks());
            EventLog.Write("ocr.end", r);
            return r;
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    /// <summary>Recognized words with positions (normalized 0..1, top-left) per page of a finished PDF.</summary>
    public static Task<List<List<OcrWord>>> ReadWordsAsync(Settings settings, string pdf, CancellationToken ct) =>
        Task.Run(() => PdfTools.ReadWords(pdf), ct);
}
