using NAPS2.Images;
using NAPS2.Images.Gdi;
using NAPS2.Scan;

namespace Scanpult.Core;

public enum ScanMode
{
    Duplex,
    Simplex,
    /// <summary>One page from the glass (book/series mode).</summary>
    Platen,
}

/// <summary>
/// Scans over eSCL (HTTP) with NAPS2.Sdk. No vendor driver, no USB handle: a jam or a dead device ends in a
/// timeout or an error, never in a hang. Every scan runs off the UI thread and is cancellable.
/// </summary>
public sealed class ScanService : IDisposable
{
    private static readonly TimeSpan PageTimeout = TimeSpan.FromSeconds(90);

    private readonly ScanningContext _context = new(new GdiImageContext());
    private ScanDevice? _device;

    /// <summary>
    /// Finds the scanner on the network (eSCL over mDNS). With a known host the device with that address is preferred,
    /// otherwise the first one found is used. Returns the device and its host (from the name, e.g. "Model (10.0.0.5)").
    /// </summary>
    public async Task<(ScanDevice device, string host)> DiscoverAsync(string preferredHost, CancellationToken ct)
    {
        var controller = new ScanController(_context);
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var found = new List<ScanDevice>();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                await foreach (var d in controller.GetDevices(Driver.Escl, cts.Token))
                {
                    EventLog.Write("scan.device", new { d.Name });
                    found.Add(d);
                    if (!string.IsNullOrWhiteSpace(preferredHost) && d.Name.Contains(preferredHost, StringComparison.OrdinalIgnoreCase))
                        return (d, preferredHost);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // discovery window over
            }
            if (found.Count > 0)
            {
                var d = found[0];
                var m = System.Text.RegularExpressions.Regex.Match(d.Name, @"\(([^()]+)\)\s*$");
                return (d, m.Success ? m.Groups[1].Value.Trim() : preferredHost);
            }
            EventLog.Write("scan.discovery-retry", new { attempt });
        }
        throw new InvalidOperationException("Kein Scanner im Netz gefunden.");
    }

    public async Task<ScanDevice> FindDeviceAsync(string host, CancellationToken ct)
    {
        if (_device is not null) return _device;
        var (device, _) = await DiscoverAsync(host, ct);
        _device = device;
        return device;
    }

    /// <summary>Forget the cached device (e.g. after the address changed).</summary>
    public void Forget() => _device = null;

    /// <summary>Scans and writes one JPEG per page into <paramref name="dir"/>; <paramref name="pageDone"/> gets each page as it arrives.</summary>
    public async Task<List<string>> ScanAsync(ScanMode mode, Settings settings, string dir, int firstNumber, Action<int, string> pageDone, CancellationToken ct)
    {
        Directory.CreateDirectory(dir);
        var device = await FindDeviceAsync(settings.PrinterHost, ct);
        var controller = new ScanController(_context) { PropagateErrors = true };
        var options = new ScanOptions
        {
            Driver = Driver.Escl,
            Device = device,
            PaperSource = mode switch
            {
                ScanMode.Duplex => PaperSource.Duplex,
                ScanMode.Simplex => PaperSource.Feeder,
                _ => PaperSource.Flatbed,
            },
            PageSize = PageSize.A4,
            Dpi = settings.Dpi,
            BitDepth = settings.Color ? BitDepth.Color : BitDepth.Grayscale,
            Quality = 90,
            // Some devices deliver feeder pages (front and back) upside down over eSCL; turn them for the preview.
            RotateDegrees = mode != ScanMode.Platen && settings.FeederPagesUpsideDown ? 180 : 0,
        };

        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(ct);
        watchdog.CancelAfter(PageTimeout);
        var files = new List<string>();
        try
        {
            await foreach (var image in controller.Scan(options, watchdog.Token))
            {
                var number = firstNumber + files.Count;
                var path = Path.Combine(dir, $"page_{number:000}.jpg");
                using (image)
                {
                    image.Save(path, ImageFileFormat.Jpeg, new ImageSaveOptions { Quality = 90 });
                }
                files.Add(path);
                pageDone(number, path);
                watchdog.CancelAfter(PageTimeout);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Der Drucker liefert keine Seite mehr.");
        }
        return files;
    }

    public void Dispose() => _context.Dispose();
}
