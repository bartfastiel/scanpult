using System.Diagnostics;
using System.Text.Json;

namespace Scanpult.Core;

public sealed record PipelineResult(bool Ok, string? Message, int Pages, int Total, double OcrSeconds, IReadOnlyList<int> BlankPages);

/// <summary>
/// Runs pipeline.py (blank pages, img2pdf, ocrmypdf + Tesseract) as a child process. It has a hard timeout and is
/// killed by its own PID if it hangs; the app itself never blocks on it.
/// </summary>
public static class OcrPipeline
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);

    public static async Task<PipelineResult> RunAsync(Settings settings, IReadOnlyList<string> images, string outPdf, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(settings.Python)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.ArgumentList.Add(AppPaths.PipelineScript);
        psi.ArgumentList.Add("--out");
        psi.ArgumentList.Add(outPdf);
        psi.ArgumentList.Add("--lang");
        psi.ArgumentList.Add(settings.OcrLanguages);
        foreach (var i in images) psi.ArgumentList.Add(i);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Python konnte nicht gestartet werden.");
        EventLog.Write("ocr.start", new { pid = p.Id, outPdf, images = images.Count, lang = settings.OcrLanguages });
        var stderrTask = p.StandardError.ReadToEndAsync(ct);
        var blanks = new List<int>();
        string? message = null;
        int pages = 0, total = images.Count;
        double secs = 0;
        var ok = false;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            while (await p.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                switch (r.GetProperty("event").GetString())
                {
                    case "page":
                        if (r.GetProperty("blank").GetBoolean()) blanks.Add(r.GetProperty("index").GetInt32());
                        break;
                    case "done":
                        ok = true;
                        pages = r.GetProperty("pages").GetInt32();
                        total = r.GetProperty("total").GetInt32();
                        secs = r.GetProperty("ocr_seconds").GetDouble();
                        break;
                    case "error":
                        message = r.GetProperty("message").GetString();
                        break;
                }
            }
            await p.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            TryKill(p);
            message = ct.IsCancellationRequested ? "Abgebrochen." : "Texterkennung hat zu lange gedauert und wurde beendet.";
            ok = false;
        }
        if (!ok && message is null)
        {
            var err = await stderrTask;
            message = $"Pipeline beendet mit Code {p.ExitCode}: {err[^Math.Min(400, err.Length)..]}";
        }
        var result = new PipelineResult(ok, message, pages, total, secs, blanks);
        EventLog.Write("ocr.end", result);
        return result;
    }

    private static void TryKill(Process p)
    {
        try
        {
            if (!p.HasExited) p.Kill(entireProcessTree: true);
        }
        catch
        {
            // already gone
        }
    }
}
