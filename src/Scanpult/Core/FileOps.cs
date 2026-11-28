using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Scanpult.Core;

public static class FileOps
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public nint hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public nint hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;

    /// <summary>Moves a file to the Windows recycle bin (restorable). Throws if that fails.</summary>
    public static void MoveToRecycleBin(string path)
    {
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = path + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
        };
        var rc = SHFileOperation(ref op);
        if (rc != 0 || op.fAnyOperationsAborted || File.Exists(path))
            throw new IOException($"Papierkorb: Fehler {rc}");
    }

    /// <summary>Runs pipeline.py with the given arguments; throws with stderr on failure.</summary>
    public static async Task RunPipelineAsync(Settings settings, TimeSpan timeout, params string[] args)
    {
        var psi = new ProcessStartInfo(AppPaths.PythonExe(settings))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        AppPaths.AddRuntimeEnv(psi);
        psi.ArgumentList.Add(AppPaths.PipelineScript);
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        using var cts = new CancellationTokenSource(timeout);
        var outTask = p.StandardOutput.ReadToEndAsync(cts.Token);
        var err = await p.StandardError.ReadToEndAsync(cts.Token);
        await p.WaitForExitAsync(cts.Token);
        var output = await outTask;
        if (p.ExitCode != 0) throw new InvalidOperationException((err + output) is { Length: > 300 } e ? e[^300..] : err + output);
    }

    /// <summary>Rewrites the PDF with a new page list (order, rotation; missing pages are removed). Text layer stays.</summary>
    public static async Task EditPdfAsync(Settings settings, string pdf, IEnumerable<(int page, int rotate)> ops)
    {
        var psi = new ProcessStartInfo(AppPaths.PythonExe(settings))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        AppPaths.AddRuntimeEnv(psi);
        psi.ArgumentList.Add(AppPaths.PipelineScript);
        psi.ArgumentList.Add("--edit");
        psi.ArgumentList.Add(pdf);
        psi.ArgumentList.Add("--ops");
        psi.ArgumentList.Add(JsonSerializer.Serialize(ops.Select(o => new { page = o.page, rotate = o.rotate })));
        using var p = Process.Start(psi)!;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var err = await p.StandardError.ReadToEndAsync(cts.Token);
        await p.WaitForExitAsync(cts.Token);
        if (p.ExitCode != 0) throw new InvalidOperationException(err.Length > 300 ? err[^300..] : err);
    }
}
