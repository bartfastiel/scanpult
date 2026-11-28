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
    public DateTimeOffset Checked { get; init; } = DateTimeOffset.Now;

    public bool PaperInFeeder => AdfState == "ScannerAdfLoaded";

    /// <summary>Short German summary of the scanner side for the status line.</summary>
    public string Summary
    {
        get
        {
            if (!NetworkReachable) return UsbPresent ? "Nur per USB erreichbar, Netz fehlt" : "Gerät nicht erreichbar";
            var adf = AdfState switch
            {
                "ScannerAdfLoaded" => "Papier im Einzug",
                "ScannerAdfEmpty" => "Einzug leer",
                "ScannerAdfJam" => "Papierstau im Einzug",
                "ScannerAdfHatchOpen" => "Einzugsdeckel offen",
                "ScannerAdfMispick" => "Einzug hat Blatt nicht gegriffen",
                "ScannerAdfDuplexPageTooShort" or "ScannerAdfDuplexPageTooLong" => "Blattlänge für Duplex ungeeignet",
                "ScannerAdfMultipickDetected" => "Mehrere Blätter gleichzeitig eingezogen",
                null => "Einzug unbekannt",
                _ => AdfState,
            };
            var state = ScannerState switch
            {
                "Idle" => "bereit",
                "Processing" => "arbeitet",
                "Testing" => "testet",
                "Stopped" => "gestoppt",
                "Down" => "gestört",
                _ => ScannerState ?? "?",
            };
            return $"Scanner {state} · {adf}";
        }
    }

    public bool IsProblem => AdfState is "ScannerAdfJam" or "ScannerAdfHatchOpen" or "ScannerAdfMispick" or "ScannerAdfMultipickDetected"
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
    private int _inkCounter;
    private IReadOnlyList<InkLevel> _ink = [];

    public event Action<DeviceState>? Changed;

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
            try { await Task.Delay(TimeSpan.FromSeconds(3), ct); } catch (OperationCanceledException) { }
        }
    }

    private async Task<DeviceState> ProbeAsync(CancellationToken ct)
    {
        var usb = Task.Run(UsbPresent, ct);
        var escl = EsclStatusAsync(ct);
        if (_ink.Count == 0 || _inkCounter++ % 20 == 0) _ink = await InkAsync(ct) ?? _ink; // until known, then every ~60 s
        var (reachable, state, adf) = await escl;
        var s = new DeviceState
        {
            UsbPresent = await usb,
            NetworkReachable = reachable,
            ScannerState = state,
            AdfState = adf,
            Ink = _ink,
        };
        var changed = _last is null || _last.UsbPresent != s.UsbPresent || _last.NetworkReachable != s.NetworkReachable
            || _last.ScannerState != s.ScannerState || _last.AdfState != s.AdfState
            || !_last.Ink.SequenceEqual(s.Ink);
        _last = s;
        if (changed)
        {
            EventLog.Write("device", new { usb = s.UsbPresent, net = s.NetworkReachable, s.ScannerState, s.AdfState, ink = s.Ink.Select(i => $"{i.Color}={i.Percent}%") });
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

    /// <summary>Ink levels from the unauthenticated status page (bar heights, full bar is about 25 px).</summary>
    private async Task<IReadOnlyList<InkLevel>?> InkAsync(CancellationToken ct)
    {
        try
        {
            var html = await _http.GetStringAsync($"http://{_host()}/general/status.html", ct);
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
            return list.OrderBy(i => Array.IndexOf(order, i.Color)).ToList();
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _http.Dispose();
    }
}
