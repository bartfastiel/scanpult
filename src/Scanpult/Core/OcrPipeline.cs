using System.Diagnostics;
using System.Text.Json;

namespace Scanpult.Core;

public sealed record PipelineResult(bool Ok, string? Message, int Pages, int Total, IReadOnlyList<int> BlankPages, int WithoutText = 0);

public sealed record OcrWord(string Text, double X, double Y, double W, double H);

/// <summary>
/// One OCR session per document: pipeline.py runs in serve mode as a child process, pages are fed while the
/// scanner is still working, and OCR runs page by page in parallel. Hard timeout; killed by its own PID if stuck.
/// </summary>
public sealed class OcrSession : IDisposable
{
    private static readonly TimeSpan FinishTimeout = TimeSpan.FromMinutes(10);

    private readonly Process _p;
    private readonly Task _reader;
    private readonly TaskCompletionSource<PipelineResult> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<int> _blanks = [];
    private readonly System.Text.StringBuilder _stderr = new();

    /// <summary>(page number, blank)</summary>
    public event Action<int, bool>? PageChecked;

    /// <summary>page number whose text has been recognized</summary>
    public event Action<int>? PageRecognized;

    public OcrSession(Settings settings)
    {
        var psi = new ProcessStartInfo(AppPaths.PythonExe(settings))
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        AppPaths.AddRuntimeEnv(psi);
        psi.ArgumentList.Add(AppPaths.PipelineScript);
        psi.ArgumentList.Add("--serve");
        psi.ArgumentList.Add("--lang");
        psi.ArgumentList.Add(settings.OcrLanguages);
        if (!settings.RemoveBlankPages) psi.ArgumentList.Add("--keep-blank");
        if (!settings.Enhance) psi.ArgumentList.Add("--no-enhance");
        _p = Process.Start(psi) ?? throw new InvalidOperationException("Die Texterkennung lässt sich nicht starten (Python fehlt?).");
        _p.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (_stderr) _stderr.AppendLine(e.Data); };
        _p.BeginErrorReadLine();
        EventLog.Write("ocr.start", new { pid = _p.Id, lang = settings.OcrLanguages });
        _reader = Task.Run(ReadLoopAsync);
    }

    public void AddPage(int number, string path, bool force = false) => Send(new { cmd = "page", index = number, path, force });

    public void DropPage(int number) => Send(new { cmd = "drop", index = number });

    public async Task<PipelineResult> FinishAsync(string outPdf, CancellationToken ct)
    {
        Send(new { cmd = "finish", @out = outPdf });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(FinishTimeout);
        try
        {
            var r = await _done.Task.WaitAsync(timeout.Token);
            EventLog.Write("ocr.end", r);
            return r;
        }
        catch (OperationCanceledException)
        {
            Kill();
            var r = new PipelineResult(false, ct.IsCancellationRequested ? "Abgebrochen" : "Texterkennung hängt und wurde beendet", 0, 0, _blanks);
            EventLog.Write("ocr.end", r);
            return r;
        }
    }

    private void Send(object msg)
    {
        try
        {
            _p.StandardInput.WriteLine(JsonSerializer.Serialize(msg));
            _p.StandardInput.Flush();
        }
        catch (Exception ex)
        {
            _done.TrySetResult(new PipelineResult(false, "Texterkennung beendet: " + ex.Message, 0, 0, _blanks));
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (await _p.StandardOutput.ReadLineAsync() is { } line)
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                switch (r.GetProperty("event").GetString())
                {
                    case "page":
                        var idx = r.GetProperty("index").GetInt32();
                        var blank = r.GetProperty("blank").GetBoolean();
                        if (blank) lock (_blanks) _blanks.Add(idx);
                        PageChecked?.Invoke(idx, blank);
                        break;
                    case "ocr":
                        PageRecognized?.Invoke(r.GetProperty("index").GetInt32());
                        break;
                    case "ocr_failed":
                        EventLog.Write("ocr.page-failed", new { index = r.GetProperty("index").GetInt32(), detail = r.GetProperty("detail").GetString() });
                        PageRecognized?.Invoke(r.GetProperty("index").GetInt32());
                        break;
                    case "done":
                        _done.TrySetResult(new PipelineResult(true, null, r.GetProperty("pages").GetInt32(), r.GetProperty("total").GetInt32(), Blanks(),
                            r.TryGetProperty("without_text", out var wt) ? wt.GetInt32() : 0));
                        break;
                    case "error":
                        _done.TrySetResult(new PipelineResult(false, r.GetProperty("message").GetString(), 0, 0, Blanks()));
                        break;
                }
            }
            await _p.WaitForExitAsync();
            string err;
            lock (_stderr) err = _stderr.ToString();
            _done.TrySetResult(new PipelineResult(false, $"Texterkennung beendet (Code {_p.ExitCode}) {err[^Math.Min(300, err.Length)..]}", 0, 0, Blanks()));
        }
        catch (Exception ex)
        {
            _done.TrySetResult(new PipelineResult(false, ex.Message, 0, 0, Blanks()));
        }
    }

    private List<int> Blanks()
    {
        lock (_blanks) return [.. _blanks.Order()];
    }

    private void Kill()
    {
        try { if (!_p.HasExited) _p.Kill(entireProcessTree: true); } catch { }
    }

    public void Dispose()
    {
        Kill();
        _p.Dispose();
    }

    /// <summary>Recognized words with positions (normalized 0..1, top-left) per page of a finished PDF.</summary>
    public static async Task<List<List<OcrWord>>> ReadWordsAsync(Settings settings, string pdf, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(AppPaths.PythonExe(settings))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        AppPaths.AddRuntimeEnv(psi);
        psi.ArgumentList.Add(AppPaths.PipelineScript);
        psi.ArgumentList.Add("--words");
        psi.ArgumentList.Add(pdf);
        using var p = Process.Start(psi)!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var json = await p.StandardOutput.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.GetProperty("pages").EnumerateArray()
                .Select(pg => pg.GetProperty("words").EnumerateArray()
                    .Select(w => new OcrWord(w.GetProperty("t").GetString() ?? "", w.GetProperty("x").GetDouble(), w.GetProperty("y").GetDouble(), w.GetProperty("w").GetDouble(), w.GetProperty("h").GetDouble()))
                    .ToList())
                .ToList();
        }
        finally
        {
            try { if (!p.HasExited) p.Kill(true); } catch { }
        }
    }
}
