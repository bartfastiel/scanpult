using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Scanpult.Core;

/// <summary>
/// Runs the Tesseract command line tool (bundled in "runtime\tesseract" for the portable build, otherwise the
/// installed one). One thread per process: pages are recognized in parallel processes instead.
/// </summary>
public static partial class Tesseract
{
    public static string Exe => AppPaths.IsPortable
        ? Path.Combine(AppPaths.RuntimeDir, "tesseract", "tesseract.exe")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tesseract-OCR", "tesseract.exe");

    public static string Tessdata => AppPaths.IsPortable
        ? Path.Combine(AppPaths.RuntimeDir, "tessdata")
        : Path.Combine(AppPaths.DataDir, "tessdata");

    public static bool Available => File.Exists(Exe) && Directory.Exists(Tessdata);

    private static async Task<(int code, string stdout, string stderr)> RunAsync(TimeSpan timeout, CancellationToken ct, params string[] args)
    {
        var psi = new ProcessStartInfo(Exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["TESSDATA_PREFIX"] = Tessdata;
        psi.Environment["OMP_THREAD_LIMIT"] = "1";
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Tesseract startet nicht.");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            var outTask = p.StandardOutput.ReadToEndAsync(cts.Token);
            var errTask = p.StandardError.ReadToEndAsync(cts.Token);
            await p.WaitForExitAsync(cts.Token);
            return (p.ExitCode, await outTask, await errTask);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            throw;
        }
    }

    [GeneratedRegex(@"Rotate:\s*(\d+)")]
    private static partial Regex RotateLine();

    [GeneratedRegex(@"Orientation confidence:\s*([\d.]+)")]
    private static partial Regex ConfidenceLine();

    /// <summary>Clockwise rotation that makes the page upright (0, 90, 180, 270); 0 if unsure.</summary>
    public static async Task<int> DetectRotationAsync(string image, CancellationToken ct)
    {
        try
        {
            var (code, stdout, stderr) = await RunAsync(TimeSpan.FromSeconds(60), ct, image, "stdout", "--psm", "0", "-l", "osd");
            var text = stdout + stderr;
            if (code != 0) return 0;
            var rot = RotateLine().Match(text);
            var conf = ConfidenceLine().Match(text);
            if (!rot.Success || !conf.Success) return 0;
            return double.Parse(conf.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) >= 2
                ? int.Parse(rot.Groups[1].Value) % 360
                : 0;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return 0;
        }
    }

    /// <summary>Recognizes the image and writes a searchable single-page PDF (image + invisible text).</summary>
    public static async Task OcrToPdfAsync(string image, string lang, int dpi, string outPdf, CancellationToken ct)
    {
        var outBase = outPdf.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? outPdf[..^4] : outPdf;
        var (code, _, stderr) = await RunAsync(TimeSpan.FromMinutes(5), ct, image, outBase, "-l", lang, "--dpi", dpi.ToString(), "pdf");
        if (code != 0 || !File.Exists(outBase + ".pdf"))
            throw new InvalidOperationException($"Tesseract: {stderr.Trim()[^Math.Min(300, stderr.Trim().Length)..]}");
    }
}
