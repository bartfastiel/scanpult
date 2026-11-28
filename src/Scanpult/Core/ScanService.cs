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
/// Scans over eSCL (HTTP) with NAPS2.Sdk. No Brother driver, no USB handle: a jam or a dead device ends in a
/// timeout or an error, never in a hang. Every scan runs off the UI thread and is cancellable.
/// </summary>
public sealed class ScanService : IDisposable
{
    private static readonly TimeSpan PageTimeout = TimeSpan.FromSeconds(90);

    private readonly ScanningContext _context = new(new GdiImageContext());
    private ScanDevice? _device;

    public async Task<ScanDevice> FindDeviceAsync(string host, CancellationToken ct)
    {
        if (_device is not null) return _device;
        var controller = new ScanController(_context);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        await foreach (var d in controller.GetDevices(Driver.Escl, cts.Token))
        {
            EventLog.Write("scan.device", new { d.Name, d.ID });
            if (d.Name.Contains(host, StringComparison.OrdinalIgnoreCase) || d.ID.Contains(host, StringComparison.OrdinalIgnoreCase)
                || d.Name.Contains("MFC-J5730DW", StringComparison.OrdinalIgnoreCase))
            {
                _device = d;
                return d;
            }
        }
        throw new InvalidOperationException($"Scanner {host} wurde im Netz nicht gefunden (eSCL).");
    }

    /// <summary>Scans and writes one JPEG per page into <paramref name="dir"/>. Returns the file paths.</summary>
    public async Task<List<string>> ScanAsync(ScanMode mode, Settings settings, string dir, Action<int> pageDone, CancellationToken ct)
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
        };

        // Watchdog: cancel when no page arrives for PageTimeout.
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(ct);
        watchdog.CancelAfter(PageTimeout);
        var files = new List<string>();
        try
        {
            await foreach (var image in controller.Scan(options, watchdog.Token))
            {
                using (image)
                {
                    var path = Path.Combine(dir, $"page_{files.Count + 1:000}.jpg");
                    image.Save(path, ImageFileFormat.Jpeg, new ImageSaveOptions { Quality = 90 });
                    files.Add(path);
                }
                pageDone(files.Count);
                watchdog.CancelAfter(PageTimeout);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Das Gerät hat {PageTimeout.TotalSeconds:0} s lang keine Seite geliefert.");
        }
        return files;
    }

    public void Dispose() => _context.Dispose();
}
