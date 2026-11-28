using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Scanpult.Core;

namespace Scanpult.ViewModels;

public enum DocStatus { Scanning, Ocr, Done, Failed }

public partial class DocumentItem : ObservableObject
{
    public required int Id { get; init; }
    public required DateTime Created { get; init; }
    public required string GenericName { get; init; }
    public required ScanMode Mode { get; init; }

    [ObservableProperty] public partial DocStatus Status { get; set; } = DocStatus.Scanning;
    [ObservableProperty] public partial string Info { get; set; } = "";
    [ObservableProperty] public partial string? FilePath { get; set; }
    /// <summary>Name typed by the user; applied as soon as the PDF exists.</summary>
    [ObservableProperty] public partial string NameDraft { get; set; } = "";
    [ObservableProperty] public partial string DisplayName { get; set; } = "";

    public string StatusText => Status switch
    {
        DocStatus.Scanning => "scannt …",
        DocStatus.Ocr => "Texterkennung …",
        DocStatus.Done => "fertig",
        _ => "Fehler",
    };

    partial void OnStatusChanged(DocStatus value) => OnPropertyChanged(nameof(StatusText));

    public object ToJson() => new { Id, DisplayName, Status = Status.ToString(), Info, FilePath, Mode = Mode.ToString(), NameDraft };
}

/// <summary>
/// The whole workflow. UI-independent: it marshals to the UI thread through the given dispatcher action, so it can
/// also be driven by the local control server.
/// </summary>
public partial class MainPageViewModel : ObservableObject, IRemoteControl, IDisposable
{
    private readonly Action<Action> _ui;
    private readonly Settings _settings = Settings.Load();
    private readonly DeviceMonitor _monitor;
    private readonly ScanService _scanner = new();
    private CancellationTokenSource? _scanCts;
    private int _nextId = 1;
    private DocumentItem? _book;
    private readonly List<string> _bookPages = [];

    public ObservableCollection<DocumentItem> Documents { get; } = [];

    [ObservableProperty] public partial DocumentItem? Selected { get; set; }
    [ObservableProperty] public partial string DeviceSummary { get; set; } = "Gerät wird gesucht …";
    [ObservableProperty] public partial bool DeviceProblem { get; set; }
    [ObservableProperty] public partial bool UsbPresent { get; set; }
    [ObservableProperty] public partial bool NetworkReachable { get; set; }
    [ObservableProperty] public partial string InkText { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<InkLevel> Ink { get; set; } = [];
    [ObservableProperty] public partial bool PaperInFeeder { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanDuplexCommand), nameof(ScanSimplexCommand), nameof(ScanPlatenCommand), nameof(FinishBookCommand), nameof(CancelCommand))]
    public partial bool IsScanning { get; set; }

    [ObservableProperty] public partial string ActivityText { get; set; } = "Bereit.";
    [ObservableProperty] public partial int BookPageCount { get; set; }
    [ObservableProperty] public partial bool BookActive { get; set; }

    public string OutputFolder
    {
        get => _settings.OutputFolder;
        set
        {
            if (value == _settings.OutputFolder || string.IsNullOrWhiteSpace(value)) return;
            _settings.OutputFolder = value.Trim();
            _settings.Save();
            EventLog.Write("ui", new { setting = "outputFolder", value = _settings.OutputFolder });
            OnPropertyChanged();
        }
    }

    /// <summary>0 = Auto (Deutsch + Englisch), 1 = Deutsch, 2 = Englisch.</summary>
    public int LanguageIndex
    {
        get => _settings.Language switch { "deu" => 1, "eng" => 2, _ => 0 };
        set
        {
            var lang = value switch { 1 => "deu", 2 => "eng", _ => "auto" };
            if (lang == _settings.Language) return;
            _settings.Language = lang;
            _settings.Save();
            EventLog.Write("ui", new { setting = "language", value = lang });
            OnPropertyChanged();
        }
    }

    public bool Color
    {
        get => _settings.Color;
        set
        {
            if (value == _settings.Color) return;
            _settings.Color = value;
            _settings.Save();
            EventLog.Write("ui", new { setting = "color", value });
            OnPropertyChanged();
        }
    }

    public int ControlPort => _settings.ControlPort;

    public MainPageViewModel(Action<Action> ui)
    {
        _ui = ui;
        Directory.CreateDirectory(AppPaths.WorkDir);
        _monitor = new DeviceMonitor(() => _settings.PrinterHost);
        _monitor.Changed += s => _ui(() => ApplyDevice(s));
        _monitor.Start();
        LoadRecentDocuments();
    }

    private void ApplyDevice(DeviceState s)
    {
        DeviceSummary = s.Summary;
        DeviceProblem = s.IsProblem || !s.NetworkReachable;
        UsbPresent = s.UsbPresent;
        NetworkReachable = s.NetworkReachable;
        PaperInFeeder = s.PaperInFeeder;
        Ink = s.Ink;
        InkText = string.Join("  ", s.Ink.Select(i => $"{i.Color} {i.Percent} %"));
    }

    private void LoadRecentDocuments()
    {
        try
        {
            if (!Directory.Exists(_settings.OutputFolder)) return;
            foreach (var f in new DirectoryInfo(_settings.OutputFolder).GetFiles("*.pdf").OrderByDescending(f => f.LastWriteTime).Take(8).Reverse())
            {
                var name = Path.GetFileNameWithoutExtension(f.Name);
                Documents.Insert(0, new DocumentItem
                {
                    Id = _nextId++, Created = f.LastWriteTime, GenericName = name, Mode = ScanMode.Duplex,
                    Status = DocStatus.Done, FilePath = f.FullName, DisplayName = name, NameDraft = name, Info = "vorhanden",
                });
            }
            Selected = Documents.FirstOrDefault();
        }
        catch (Exception ex)
        {
            EventLog.Write("error", new { where = "loadRecent", ex.Message });
        }
    }

    private bool CanScan() => !IsScanning;

    [RelayCommand(CanExecute = nameof(CanScan))]
    private Task ScanDuplex() => StartScanAsync(ScanMode.Duplex);

    [RelayCommand(CanExecute = nameof(CanScan))]
    private Task ScanSimplex() => StartScanAsync(ScanMode.Simplex);

    /// <summary>Book/series: scan one page from the glass and append it to the open book document.</summary>
    [RelayCommand(CanExecute = nameof(CanScan))]
    private Task ScanPlaten() => StartScanAsync(ScanMode.Platen);

    private bool CanFinishBook() => !IsScanning && BookActive && BookPageCount > 0;

    [RelayCommand(CanExecute = nameof(CanFinishBook))]
    private void FinishBook()
    {
        EventLog.Write("ui", new { button = "book-finish", pages = _bookPages.Count });
        if (_book is null) return;
        var doc = _book;
        var pages = _bookPages.ToList();
        _book = null;
        _bookPages.Clear();
        BookActive = false;
        BookPageCount = 0;
        FinishBookCommand.NotifyCanExecuteChanged();
        _ = RunOcrAsync(doc, pages);
    }

    private bool CanCancel() => IsScanning || BookActive;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        EventLog.Write("ui", new { button = "cancel", scanning = IsScanning, book = BookActive });
        if (IsScanning)
        {
            _scanCts?.Cancel();
            ActivityText = "Breche ab …";
        }
        else if (BookActive && _book is not null)
        {
            _book.Status = DocStatus.Failed;
            _book.Info = "Buch verworfen";
            _book = null;
            _bookPages.Clear();
            BookActive = false;
            BookPageCount = 0;
            ActivityText = "Buch verworfen.";
            CancelCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand]
    private void ApplyName(DocumentItem? doc)
    {
        doc ??= Selected;
        if (doc is null) return;
        EventLog.Write("ui", new { button = "rename", doc.Id, name = doc.NameDraft });
        if (doc.Status == DocStatus.Done) RenameFile(doc);
        else doc.Info = "Name wird übernommen, sobald das PDF fertig ist";
    }

    [RelayCommand]
    private void OpenFolder()
    {
        EventLog.Write("ui", new { button = "open-folder" });
        try
        {
            Directory.CreateDirectory(_settings.OutputFolder);
            var target = Selected?.FilePath is { } p && File.Exists(p) ? $"/select,\"{p}\"" : $"\"{_settings.OutputFolder}\"";
            System.Diagnostics.Process.Start("explorer.exe", target);
        }
        catch (Exception ex)
        {
            ActivityText = "Ordner lässt sich nicht öffnen: " + ex.Message;
        }
    }

    private async Task StartScanAsync(ScanMode mode)
    {
        EventLog.Write("ui", new { button = mode.ToString().ToLowerInvariant(), paperInFeeder = PaperInFeeder });
        if (IsScanning) return;
        if (mode != ScanMode.Platen && _monitor.Current is { NetworkReachable: true, PaperInFeeder: false })
        {
            ActivityText = "Kein Papier im Einzug. Bitte einlegen und erneut drücken.";
            return;
        }

        DocumentItem doc;
        if (mode == ScanMode.Platen && _book is not null)
        {
            doc = _book;
        }
        else
        {
            var number = _settings.NextNumber++;
            _settings.Save();
            var generic = DocumentNaming.Generic(DateTime.Now, number);
            doc = new DocumentItem { Id = _nextId++, Created = DateTime.Now, GenericName = generic, Mode = mode, DisplayName = generic };
            Documents.Insert(0, doc);
            if (mode == ScanMode.Platen)
            {
                _book = doc;
                BookActive = true;
            }
        }

        IsScanning = true;
        CancelCommand.NotifyCanExecuteChanged();
        doc.Status = DocStatus.Scanning;
        ActivityText = mode switch
        {
            ScanMode.Duplex => "Scanne beidseitig …",
            ScanMode.Simplex => "Scanne einseitig …",
            _ => $"Scanne Seite {_bookPages.Count + 1} vom Glas …",
        };
        _scanCts = new CancellationTokenSource();
        var dir = Path.Combine(AppPaths.WorkDir, $"{doc.GenericName}_{doc.Id}");
        if (mode == ScanMode.Platen) dir = Path.Combine(dir, $"p{_bookPages.Count + 1:000}");
        var started = DateTime.Now;
        try
        {
            var token = _scanCts.Token;
            var files = await Task.Run(() => _scanner.ScanAsync(mode, _settings, dir,
                n => _ui(() => ActivityText = $"{n} Seite(n) empfangen …"), token));
            var secs = (DateTime.Now - started).TotalSeconds;
            EventLog.Write("scan.done", new { doc.Id, mode = mode.ToString(), pages = files.Count, seconds = Math.Round(secs, 1) });
            if (files.Count == 0) throw new InvalidOperationException("Das Gerät hat keine Seite geliefert.");
            if (mode == ScanMode.Platen)
            {
                _bookPages.AddRange(files);
                BookPageCount = _bookPages.Count;
                doc.Info = $"{BookPageCount} Seite(n) vom Glas. Umblättern und „Weiter“ oder „Fertig“.";
                ActivityText = $"Seite {BookPageCount} gescannt. Umblättern, dann „Weiter“.";
            }
            else
            {
                ActivityText = $"{files.Count} Seite(n) in {secs:0} s gescannt. Texterkennung läuft, du kannst weiterscannen.";
                _ = RunOcrAsync(doc, files);
            }
        }
        catch (Exception ex)
        {
            var msg = ex is OperationCanceledException ? "Abgebrochen." : Friendly(ex);
            EventLog.Write("scan.error", new { doc.Id, mode = mode.ToString(), type = ex.GetType().Name, ex.Message });
            ActivityText = msg;
            if (mode != ScanMode.Platen || _bookPages.Count == 0)
            {
                doc.Status = DocStatus.Failed;
                doc.Info = msg;
                if (mode == ScanMode.Platen) { _book = null; BookActive = false; }
            }
            else
            {
                doc.Info = $"{_bookPages.Count} Seite(n). Letzte Seite fehlgeschlagen: {msg}";
            }
            _ = _monitor.RefreshNowAsync();
        }
        finally
        {
            IsScanning = false;
            _scanCts?.Dispose();
            _scanCts = null;
            CancelCommand.NotifyCanExecuteChanged();
            FinishBookCommand.NotifyCanExecuteChanged();
        }
    }

    private static string Friendly(Exception ex)
    {
        var s = (ex.Message + " " + ex.InnerException?.Message).ToLowerInvariant();
        if (s.Contains("jam")) return "Papierstau. Bitte Papier entfernen, Deckel schließen und neu starten.";
        if (s.Contains("no pages") || s.Contains("feeder empty") || s.Contains("noPages".ToLowerInvariant())) return "Kein Papier im Einzug.";
        if (s.Contains("busy")) return "Das Gerät ist beschäftigt. Gleich noch einmal versuchen.";
        return ex.Message;
    }

    private async Task RunOcrAsync(DocumentItem doc, List<string> files)
    {
        doc.Status = DocStatus.Ocr;
        doc.Info = $"{files.Count} Seite(n), Texterkennung …";
        var baseName = string.IsNullOrWhiteSpace(doc.NameDraft) || doc.NameDraft == doc.GenericName
            ? doc.GenericName
            : DocumentNaming.FromUserName(doc.Created, doc.NameDraft);
        string outPdf;
        try
        {
            Directory.CreateDirectory(_settings.OutputFolder);
            outPdf = DocumentNaming.Unique(_settings.OutputFolder, baseName);
        }
        catch (Exception ex)
        {
            doc.Status = DocStatus.Failed;
            doc.Info = "Ablageordner nicht erreichbar: " + ex.Message;
            return;
        }

        var result = await Task.Run(() => OcrPipeline.RunAsync(_settings, files, outPdf, CancellationToken.None));
        _ui(() =>
        {
            if (!result.Ok)
            {
                doc.Status = DocStatus.Failed;
                doc.Info = result.Message ?? "Texterkennung fehlgeschlagen";
                return;
            }
            doc.FilePath = outPdf;
            doc.DisplayName = Path.GetFileNameWithoutExtension(outPdf);
            var blanks = result.BlankPages.Count > 0 ? $", {result.BlankPages.Count} leere entfernt" : "";
            doc.Info = $"{result.Pages} Seite(n){blanks}, OCR {result.OcrSeconds:0} s";
            doc.Status = DocStatus.Done;
            // Apply a name typed meanwhile.
            if (!string.IsNullOrWhiteSpace(doc.NameDraft) && DocumentNaming.FromUserName(doc.Created, doc.NameDraft) != doc.DisplayName
                && doc.NameDraft != doc.GenericName)
                RenameFile(doc);
            else if (string.IsNullOrWhiteSpace(doc.NameDraft))
                doc.NameDraft = "";
            // Show the new document unless the user is busy naming another one.
            if (Selected is null || Selected.Status != DocStatus.Done || Selected == doc || string.IsNullOrWhiteSpace(Selected.NameDraft) || Selected.NameDraft == Selected.DisplayName)
                Selected = doc;
            EventLog.Write("doc.ready", doc.ToJson());
            TryCleanup(files);
        });
    }

    private void RenameFile(DocumentItem doc)
    {
        if (doc.FilePath is null || !File.Exists(doc.FilePath)) return;
        var baseName = DocumentNaming.FromUserName(doc.Created, doc.NameDraft);
        if (baseName == doc.DisplayName) return;
        try
        {
            var target = DocumentNaming.Unique(Path.GetDirectoryName(doc.FilePath)!, baseName);
            File.Move(doc.FilePath, target);
            EventLog.Write("doc.renamed", new { doc.Id, from = doc.FilePath, to = target });
            doc.FilePath = target;
            doc.DisplayName = Path.GetFileNameWithoutExtension(target);
            doc.Info = "umbenannt";
        }
        catch (Exception ex)
        {
            doc.Info = "Umbenennen fehlgeschlagen: " + ex.Message;
            EventLog.Write("error", new { where = "rename", doc.Id, ex.Message });
        }
    }

    private static void TryCleanup(List<string> files)
    {
        try
        {
            foreach (var dir in files.Select(Path.GetDirectoryName).Distinct())
                if (dir is not null && dir.StartsWith(AppPaths.WorkDir, StringComparison.OrdinalIgnoreCase))
                    Directory.Delete(dir.Contains(Path.DirectorySeparatorChar + "p0") ? Path.GetDirectoryName(dir)! : dir, true);
        }
        catch
        {
            // work files are disposable
        }
    }

    // ---- remote control ----

    public object GetState()
    {
        object? state = null;
        var done = new ManualResetEventSlim();
        _ui(() =>
        {
            state = new
            {
                version = typeof(MainPageViewModel).Assembly.GetName().Version?.ToString(3),
                pid = Environment.ProcessId,
                device = _monitor.Current,
                DeviceSummary,
                IsScanning,
                ActivityText,
                BookActive,
                BookPageCount,
                OutputFolder,
                language = _settings.Language,
                color = _settings.Color,
                selected = Selected?.Id,
                documents = Documents.Take(15).Select(d => d.ToJson()).ToList(),
            };
            done.Set();
        });
        done.Wait(TimeSpan.FromSeconds(5));
        return state ?? new { error = "UI thread did not answer within 5 s" };
    }

    public Task<object> ExecuteAsync(string command, IReadOnlyDictionary<string, string> args)
    {
        var tcs = new TaskCompletionSource<object>();
        _ui(() =>
        {
            try
            {
                switch (command)
                {
                    case "duplex": _ = ScanDuplexCommand.ExecuteAsync(null); break;
                    case "simplex": _ = ScanSimplexCommand.ExecuteAsync(null); break;
                    case "platen": _ = ScanPlatenCommand.ExecuteAsync(null); break;
                    case "book-finish": FinishBookCommand.Execute(null); break;
                    case "cancel": CancelCommand.Execute(null); break;
                    case "rename":
                        var doc = Documents.FirstOrDefault(d => args.TryGetValue("id", out var id) && d.Id.ToString() == id) ?? Selected;
                        if (doc is null || !args.TryGetValue("name", out var name)) throw new ArgumentException("rename needs id and name");
                        doc.NameDraft = name;
                        ApplyName(doc);
                        break;
                    case "show": ShowRequested?.Invoke(); break;
                    case "quit":
                        // answer the HTTP request first, then exit
                        _ = Task.Delay(400).ContinueWith(_ => _ui(() => QuitRequested?.Invoke()));
                        break;
                    default: throw new ArgumentException($"unknown command '{command}'");
                }
                tcs.SetResult(new { ok = true, command });
            }
            catch (Exception ex)
            {
                tcs.SetResult(new { ok = false, command, error = ex.Message });
            }
        });
        return tcs.Task;
    }

    public event Action? ShowRequested;
    public event Action? QuitRequested;

    public void Dispose()
    {
        _scanCts?.Cancel();
        _monitor.Dispose();
        _scanner.Dispose();
    }
}
