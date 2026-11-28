using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scanpult.Core;

/// <summary>Locations of Scanpult's own data. Everything stays on this PC.</summary>
public static class AppPaths
{
    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scanpult");

    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string EventsFile => Path.Combine(DataDir, "events.jsonl");
    public static string TokenFile => Path.Combine(DataDir, "control-token");
    public static string WorkDir => Path.Combine(DataDir, "work");

    public static string PipelineScript => Path.Combine(AppContext.BaseDirectory, "pipeline.py");

    /// <summary>Portable build: Python, Tesseract and the language models ship in "runtime" next to the exe.</summary>
    public static string RuntimeDir => Path.Combine(AppContext.BaseDirectory, "runtime");

    private static string BundledPython => Path.Combine(RuntimeDir, "python", "python.exe");

    public static bool IsPortable => File.Exists(BundledPython);

    /// <summary>The Python to run the pipeline with: the bundled one if present, otherwise the configured one.</summary>
    public static string PythonExe(Settings settings) => IsPortable ? BundledPython : settings.Python;

    /// <summary>Tells pipeline.py where Tesseract and the language models are (bundled or installed).</summary>
    public static void AddRuntimeEnv(System.Diagnostics.ProcessStartInfo psi)
    {
        if (!IsPortable) return;
        psi.Environment["SCANPULT_TESSERACT"] = Path.Combine(RuntimeDir, "tesseract");
        psi.Environment["SCANPULT_TESSDATA"] = Path.Combine(RuntimeDir, "tessdata");
        psi.Environment["PYTHONNOUSERSITE"] = "1";
    }
}

public sealed class Settings
{
    public string OutputFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Scans");

    public int NextNumber { get; set; } = 1;

    /// <summary>auto (= deu+eng), deu or eng.</summary>
    public string Language { get; set; } = "auto";

    public bool Color { get; set; } = true;
    public bool Duplex { get; set; } = true;
    public bool RemoveBlankPages { get; set; } = true;
    public bool Enhance { get; set; } = true;
    /// <summary>Width of the document list in px; 0 = hidden.</summary>
    public double ListWidth { get; set; } = 260;
    public int Dpi { get; set; } = 300;
    /// <summary>Network address of the scanner; found automatically (eSCL/mDNS) and remembered.</summary>
    public string PrinterHost { get; set; } = "";

    /// <summary>Some devices deliver feeder pages upside down over eSCL; they are turned on arrival for the preview.</summary>
    public bool FeederPagesUpsideDown { get; set; } = true;
    public string Python { get; set; } = "python";
    public int ControlPort { get; set; } = 47811;

    private static readonly JsonSerializerOptions s_json = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(AppPaths.SettingsFile)) ?? new Settings();
        }
        catch (Exception ex)
        {
            EventLog.Write("error", new { where = "settings.load", ex.Message });
        }
        return new Settings();
    }

    public void Save()
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        var tmp = AppPaths.SettingsFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, s_json));
        File.Move(tmp, AppPaths.SettingsFile, overwrite: true);
    }

    public string OcrLanguages => Language switch
    {
        "deu" => "deu",
        "eng" => "eng",
        "none" => "none",
        _ => "deu+eng",
    };
}

/// <summary>
/// Append-only JSON Lines log of everything that happens: button presses, scans, results, device state changes.
/// Claude (or anyone) can follow it with tail; it never leaves the PC.
/// </summary>
public static class EventLog
{
    private static readonly object s_lock = new();
    private static readonly JsonSerializerOptions s_json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static event Action<string>? Written;

    public static void Write(string kind, object? data = null)
    {
        var line = JsonSerializer.Serialize(new { ts = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz"), kind, data }, s_json);
        lock (s_lock)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                File.AppendAllText(AppPaths.EventsFile, line + Environment.NewLine);
            }
            catch
            {
                // logging must never crash the app
            }
        }
        Written?.Invoke(line);
    }
}
