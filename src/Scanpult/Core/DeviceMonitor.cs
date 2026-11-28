using System.Management;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Scanpult.Core;

public sealed record InkLevel(string Color, int Percent);

public sealed record DeviceState
{
    public bool UsbPresent { get; init; }
    public bool NetworkReachable { get; init; }
    /// <summary>eSCL scanner state: Idle, Processing, Testing, Stopped, Down, or null if unknown.</summary>
    public string? ScannerState { get; init; }
    /// <summary>eSCL AdfState, e.g. ScannerAdfLoaded, ScannerAdfEmpty, ScannerAdfJam, ScannerAdfHatchOpen.</summary>
    public string? AdfState { get; init; }
    public IReadOnlyList<InkLevel> Ink { get; init; } = [];
    /// <summary>Text on the printer's display as shown on its web page, e.g. "Bereit", "Papierstau".</summary>
    public string? DisplayMessage { get; init; }
    /// <summary>Ok, Warning or Error (from the web page's css class).</summary>
    public string? DisplaySeverity { get; init; }
    public DateTimeOffset Checked { get; init; } = DateTimeOffset.Now;

    public bool PaperInFeeder => AdfState == "ScannerAdfLoaded";

    /// <summary>Short German status, only for problems (an empty string means: all fine).</summary>
    public string Summary
    {
        get
        {
            if (!NetworkReachable) return "Drucker nicht erreichbar";
            var adf = AdfState switch
            {
                "ScannerAdfJam" => "Papierstau im Einzug",
                "ScannerAdfHatchOpen" => "Einzugsdeckel offen",
                "ScannerAdfMispick" => "Blatt nicht eingezogen",
                "ScannerAdfDuplexPageTooShort" or "ScannerAdfDuplexPageTooLong" => "Blattlänge passt nicht",
                "ScannerAdfMultipickDetected" => "Mehrere Blätter eingezogen",
                _ => "",
            };
            if (adf.Length > 0) return adf;
            if (ScanRelevantDisplay) return DisplayMessage!;
            return ScannerState is "Stopped" or "Down" ? "Scanner gestört" : "";
        }
    }

    /// <summary>Display messages that affect scanning (printing-only ones like paper tray or ink are ignored here).</summary>
    public bool ScanRelevantDisplay => DisplaySeverity is "Error" or "Warning" && !string.IsNullOrWhiteSpace(DisplayMessage)
        && System.Text.RegularExpressions.Regex.IsMatch(DisplayMessage!, "(?i)vorlage|dokument|scanner|scan");

    public bool IsProblem => ScanRelevantDisplay || AdfState is "ScannerAdfJam" or "ScannerAdfHatchOpen" or "ScannerAdfMispick" or "ScannerAdfMultipickDetected"
        || ScannerState is "Stopped" or "Down";
}

/// <summary>
/// Polls the device every few seconds on a background task. Every probe has its own short timeout, so a hanging
/// device can never block the UI or the next probe.
/// </summary>
public sealed class DeviceMonitor : IDisposable
{
    private static readonly XNamespace Pwg = "http://www.pwg.org/schemas/2010/12/sm";
    private static readonly XNamespace Scan = "http://schemas.hp.com/imaging/escl/2011/05/03";

    private readonly Func<string> _host;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(3) };
    private readonly CancellationTokenSource _cts = new();
    private DeviceState? _last;
    private IReadOnlyList<InkLevel> _ink = [];

    public event Action<DeviceState>? Changed;

    /// <summary>Auto mode: poll the small eSCL status every 0.4 s so inserted paper is seen almost instantly.</summary>
    public bool FastPoll { get; set; }

    private int _round;

    public DeviceState? Current => _last;

    public DeviceMonitor(Func<string> host) => _host = host;

    public void Start() => _ = Task.Run(() => LoopAsync(_cts.Token));

    public Task<DeviceState> RefreshNowAsync() => ProbeAsync(_cts.Token);

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await ProbeAsync(ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                EventLog.Write("error", new { where = "device.probe", ex.Message });
            }
            try { await Task.Delay(FastPoll ? TimeSpan.FromMilliseconds(400) : TimeSpan.FromSeconds(3), ct); } catch (OperationCanceledException) { }
        }
    }

    private async Task<DeviceState> ProbeAsync(CancellationToken ct)
    {
        var usb = Task.Run(UsbPresent, ct);
        var escl = EsclStatusAsync(ct);
        // the web page (display message, ink) is heavier: in fast mode only every ~4 s
        var fetchWeb = !FastPoll || _round++ % 10 == 0 || _last is null;
        var web = fetchWeb ? await WebStatusAsync(ct) : (_last!.DisplayMessage, _last.DisplaySeverity, (IReadOnlyList<InkLevel>?)null);
        if (web.Item3 is { Count: > 0 }) _ink = web.Item3;
        var (reachable, state, adf) = await escl;
        var s = new DeviceState
        {
            UsbPresent = await usb,
            NetworkReachable = reachable,
            ScannerState = state,
            AdfState = adf,
            Ink = _ink,
            DisplayMessage = web.Item1,
            DisplaySeverity = web.Item2,
        };
        var changed = _last is null || _last.UsbPresent != s.UsbPresent || _last.NetworkReachable != s.NetworkReachable
            || _last.ScannerState != s.ScannerState || _last.AdfState != s.AdfState
            || _last.DisplayMessage != s.DisplayMessage || _last.DisplaySeverity != s.DisplaySeverity
            || !_last.Ink.SequenceEqual(s.Ink);
        _last = s;
        if (changed)
        {
            EventLog.Write("device", new { usb = s.UsbPresent, net = s.NetworkReachable, s.ScannerState, s.AdfState, display = s.DisplayMessage, s.DisplaySeverity, ink = s.Ink.Select(i => $"{i.Color}={i.Percent}%") });
            Changed?.Invoke(s);
        }
        return s;
    }

    private static bool UsbPresent()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT DeviceID FROM Win32_PnPEntity WHERE DeviceID LIKE 'USB\\\\VID_04F9&PID_03D5%'");
            using var results = searcher.Get();
            return results.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    private async Task<(bool reachable, string? state, string? adf)> EsclStatusAsync(CancellationToken ct)
    {
        try
        {
            var xml = XDocument.Parse(await _http.GetStringAsync($"http://{_host()}/eSCL/ScannerStatus", ct));
            var root = xml.Root!;
            return (true, root.Element(Pwg + "State")?.Value, root.Element(Scan + "AdfState")?.Value);
        }
        catch
        {
            return (false, null, null);
        }
    }

    /// <summary>Display message and ink levels from the unauthenticated status page (full ink bar is about 25 px).</summary>
    private async Task<(string? message, string? severity, IReadOnlyList<InkLevel>? ink)> WebStatusAsync(CancellationToken ct)
    {
        try
        {
            var html = await _http.GetStringAsync($"http://{_host()}/general/status.html", ct);
            var moni = Regex.Match(html, "class=\"moni moni(\\w+)\">([^<]*)<");
            string? message = moni.Success ? System.Net.WebUtility.HtmlDecode(moni.Groups[2].Value).Trim() : null;
            string? severity = moni.Success ? moni.Groups[1].Value : null;
            var list = new List<InkLevel>();
            foreach (Match m in Regex.Matches(html, "alt=\"(\\w+)\" class=\"tonerremain\" height=\"(\\d+)\""))
            {
                var name = m.Groups[1].Value switch
                {
                    "Black" => "BK",
                    "Cyan" => "C",
                    "Magenta" => "M",
                    "Yellow" => "Y",
                    var n => n,
                };
                var pct = Math.Clamp(int.Parse(m.Groups[2].Value) * 100 / 25, 0, 100);
                list.Add(new InkLevel(name, pct));
            }
            var order = new[] { "BK", "C", "M", "Y" };
            return (message, severity, list.OrderBy(i => Array.IndexOf(order, i.Color)).ToList());
        }
        catch
        {
            return (null, null, null);
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _http.Dispose();
    }
}
