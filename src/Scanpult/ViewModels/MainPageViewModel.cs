using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Scanpult.Core;

namespace Scanpult.ViewModels;

public enum DocStatus { Scanning, Ocr, Done, Failed }

public enum PageState { Scanned, Blank, Recognized }

public partial class PageItem : ObservableObject
{
    public required int Number { get; init; }
    public required string ImagePath { get; init; }
    [ObservableProperty] public partial PageState State { get; set; }
}

public partial class DocumentItem : ObservableObject
{
    public required int Id { get; init; }
    public required DateTime Created { get; init; }
    public required string GenericName { get; init; }
    public required ScanMode Mode { get; init; }

    public ObservableCollection<PageItem> Pages { get; } = [];

    [ObservableProperty] public partial DocStatus Status { get; set; } = DocStatus.Scanning;
    [ObservableProperty] public partial string Info { get; set; } = "";
    [ObservableProperty] public partial string? FilePath { get; set; }
    [ObservableProperty] public partial string NameDraft { get; set; } = "";
    [ObservableProperty] public partial string DisplayName { get; set; } = "";
    [ObservableProperty] public partial int PdfPages { get; set; }

    internal OcrSession? Ocr { get; set; }

    public int Scanned => Pages.Count;
    public int Blank => Pages.Count(p => p.State == PageState.Blank);
    public int Recognized => Pages.Count(p => p.State == PageState.Recognized);
    public int Content => Scanned - Blank;

    /// <summary>One short line for the list: what is going on with this document.</summary>
    public void RefreshInfo()
    {
        static string Pg(int n) => n == 1 ? "1 Seite" : $"{n} Seiten";
        Info = Status switch
        {
            DocStatus.Scanning when Mode == ScanMode.Platen => $"{Pg(Scanned)} vom Glas",
            DocStatus.Scanning => Scanned == 0 ? "scannt …" : $"scannt · {Pg(Scanned)}",
            DocStatus.Ocr => $"Text wird erkannt · {Recognized} von {Content}",
            DocStatus.Done => Pg(PdfPages) + (Blank > 0 ? $" · {Blank} leere entfernt" : ""),
            _ => Info,
        };
    }

    public object ToJson() => new { Id, DisplayName, Status = Status.ToString(), Info, FilePath, Mode = Mode.ToString(), NameDraft, Scanned, Blank, Recognized, PdfPages };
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
    private int _autoGeneration;

    public ObservableCollection<DocumentItem> Documents { get; } = [];

    [ObservableProperty] public partial DocumentItem? Selected { get; set; }

    // ---- device ----
    [ObservableProperty] public partial string DeviceSummary { get; set; } = "Suche den Drucker …";
    [ObservableProperty] public partial bool DeviceProblem { get; set; }
    [ObservableProperty] public partial bool UsbPresent { get; set; }
    [ObservableProperty] public partial bool NetworkReachable { get; set; }
    [ObservableProperty] public partial IReadOnlyList<InkLevel> Ink { get; set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(ScanDuplexCommand), nameof(ScanSimplexCommand))]
    public partial bool PaperInFeeder { get; set; }

    // ---- activity ----
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(ScanDuplexCommand), nameof(ScanSimplexCommand), nameof(ScanPlatenCommand), nameof(FinishBookCommand), nameof(CancelCommand))]
    public partial bool IsScanning { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActivity))]
    public partial string ActivityText { get; set; } = "";

    public bool HasActivity => ActivityText.Length > 0;

    [ObservableProperty] public partial bool ActivityIsError { get; set; }

    /// <summary>Something is running (shows the progress bar); false for hints and errors.</summary>
    [ObservableProperty] public partial bool ActivityBusy { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FinishBookCommand), nameof(ScanCommand), nameof(ScanDuplexCommand), nameof(ScanSimplexCommand), nameof(CancelCommand))]
    public partial bool BookActive { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FinishBookCommand))]
    public partial int BookPageCount { get; set; }

    /// <summary>Scan automatically as soon as paper is put into the feeder.</summary>
    [ObservableProperty] public partial bool AutoScan { get; set; }

    partial void OnAutoScanChanged(bool value)
    {
        EventLog.Write("ui", new { setting = "autoScan", value });
        if (value && PaperInFeeder && !IsScanning) ScheduleAutoScan();
    }

    // ---- persisted settings ----

    /// <summary>0 = Beidseitig (Einzug), 1 = Einseitig (Einzug), 2 = Vom Glas.</summary>
    public int SourceIndex
    {
        get => _glass ? 2 : _settings.Duplex ? 0 : 1;
        set
        {
            if (value == SourceIndex || BookActive) return;
            _glass = value == 2;
            if (value < 2) _settings.Duplex = value == 0;
            _settings.Save();
            EventLog.Write("ui", new { setting = "source", value = value switch { 0 => "duplex", 1 => "simplex", _ => "glass" } });
            OnPropertyChanged();
            OnPropertyChanged(nameof(Duplex));
            OnPropertyChanged(nameof(IsGlass));
            ScanCommand.NotifyCanExecuteChanged();
            if (_glass) AutoScan = false;
            UpdateActivity();
        }
    }

    private bool _glass;

    public bool IsGlass => _glass;

    public bool Duplex
    {
        get => _settings.Duplex;
        set
        {
            if (value == _settings.Duplex) return;
            _settings.Duplex = value;
            _settings.Save();
            EventLog.Write("ui", new { setting = "duplex", value });
            OnPropertyChanged();
            OnPropertyChanged(nameof(SourceIndex));
        }
    }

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
            OnPropertyChanged(nameof(OutputFolderName));
        }
    }

    public string OutputFolderName => Path.GetFileName(_settings.OutputFolder.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : _settings.OutputFolder;

    /// <summary>0 = Deutsch und Englisch, 1 = Deutsch, 2 = Englisch.</summary>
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

    /// <summary>0 = Farbe, 1 = Graustufen.</summary>
    public int ColorIndex
    {
        get => _settings.Color ? 0 : 1;
        set
        {
            var color = value == 0;
            if (color == _settings.Color) return;
            _settings.Color = color;
            _settings.Save();
            EventLog.Write("ui", new { setting = "color", value = color });
            OnPropertyChanged();
        }
    }

    /// <summary>0 = 150, 1 = 200, 2 = 300, 3 = 600 dpi.</summary>
    public int DpiIndex
    {
        get => _settings.Dpi switch { 150 => 0, 200 => 1, 600 => 3, _ => 2 };
        set
        {
            var dpi = value switch { 0 => 150, 1 => 200, 3 => 600, _ => 300 };
            if (dpi == _settings.Dpi) return;
            _settings.Dpi = dpi;
            _settings.Save();
            EventLog.Write("ui", new { setting = "dpi", value = dpi });
            OnPropertyChanged();
        }
    }

    public bool RemoveBlankPages
    {
        get => _settings.RemoveBlankPages;
        set
        {
            if (value == _settings.RemoveBlankPages) return;
            _settings.RemoveBlankPages = value;
            _settings.Save();
            EventLog.Write("ui", new { setting = "removeBlankPages", value });
            OnPropertyChanged();
        }
    }

    public bool Enhance
    {
        get => _settings.Enhance;
        set
        {
            if (value == _settings.Enhance) return;
            _settings.Enhance = value;
            _settings.Save();
            EventLog.Write("ui", new { setting = "enhance", value });
            OnPropertyChanged();
        }
    }

    public string PrinterHost => _settings.PrinterHost;
    public int ControlPort => _settings.ControlPort;
    internal Settings Settings => _settings;

    public MainPageViewModel(Action<Action> ui)
    {
        _ui = ui;
        Directory.CreateDirectory(AppPaths.WorkDir);
        CleanOldWork();
        _monitor = new DeviceMonitor(() => _settings.PrinterHost);
        _monitor.Changed += s => _ui(() => ApplyDevice(s));
        _monitor.Start();
        LoadRecentDocuments();
    }

    private void ApplyDevice(DeviceState s)
    {
        var paperArrived = s.PaperInFeeder && !PaperInFeeder;
        DeviceSummary = s.Summary;
        DeviceProblem = s.IsProblem || !s.NetworkReachable;
        UsbPresent = s.UsbPresent;
        NetworkReachable = s.NetworkReachable;
        PaperInFeeder = s.PaperInFeeder;
        Ink = s.Ink;
        ScanPlatenCommand.NotifyCanExecuteChanged();
        if (paperArrived && AutoScan && !IsScanning) ScheduleAutoScan();
    }

    private void ScheduleAutoScan()
    {
        var generation = ++_autoGeneration;
        // a moment to straighten the stack
        _ = Task.Delay(TimeSpan.FromSeconds(2.5)).ContinueWith(_ => _ui(() =>
        {
            if (generation != _autoGeneration || !AutoScan || IsScanning || !PaperInFeeder || BookActive) return;
            EventLog.Write("auto.scan", new { duplex = Duplex });
            _ = StartScanAsync(Duplex ? ScanMode.Duplex : ScanMode.Simplex);
        }));
    }

    private void LoadRecentDocuments()
    {
        try
        {
            if (!Directory.Exists(_settings.OutputFolder)) return;
            foreach (var f in new DirectoryInfo(_settings.OutputFolder).GetFiles("*.pdf").OrderByDescending(f => f.LastWriteTime).Take(12).Reverse())
            {
                var name = Path.GetFileNameWithoutExtension(f.Name);
                Documents.Insert(0, new DocumentItem
                {
                    Id = _nextId++, Created = f.LastWriteTime, GenericName = name, Mode = ScanMode.Duplex,
                    Status = DocStatus.Done, FilePath = f.FullName, DisplayName = name, NameDraft = name,
                    Info = f.LastWriteTime.Date == DateTime.Today ? $"heute {f.LastWriteTime:HH:mm}" : $"{f.LastWriteTime:dd.MM.yyyy}",
                });
            }
            Selected = Documents.FirstOrDefault();
        }
        catch (Exception ex)
        {
            EventLog.Write("error", new { where = "loadRecent", ex.Message });
        }
    }

    public void ReloadDocuments()
    {
        var busy = Documents.Where(d => d.Status is DocStatus.Scanning or DocStatus.Ocr).ToList();
        Documents.Clear();
        LoadRecentDocuments();
        foreach (var d in busy) Documents.Insert(0, d);
    }

    // ---- commands ----

    private bool CanScanFeeder() => !IsScanning && !BookActive && PaperInFeeder;

    private bool CanScanSelected() => _glass ? CanScanPlaten() : CanScanFeeder();

    /// <summary>Scan with the selected source; on the glass every press adds one page to the open document.</summary>
    [RelayCommand(CanExecute = nameof(CanScanSelected))]
    private Task Scan() => _glass ? StartScanAsync(ScanMode.Platen) : StartScanAsync(Duplex ? ScanMode.Duplex : ScanMode.Simplex);

    [RelayCommand(CanExecute = nameof(CanScanFeeder))]
    private Task ScanDuplex() => StartScanAsync(ScanMode.Duplex);

    [RelayCommand(CanExecute = nameof(CanScanFeeder))]
    private Task ScanSimplex() => StartScanAsync(ScanMode.Simplex);

    private bool CanScanPlaten() => !IsScanning && NetworkReachable;

    partial void OnNetworkReachableChanged(bool value) => ScanCommand.NotifyCanExecuteChanged();

    /// <summary>Book/series: one page from the glass, appended to the open book.</summary>
    [RelayCommand(CanExecute = nameof(CanScanPlaten))]
    private Task ScanPlaten() => StartScanAsync(ScanMode.Platen);

    private bool CanFinishBook() => !IsScanning && BookActive && BookPageCount > 0;

    [RelayCommand(CanExecute = nameof(CanFinishBook))]
    private void FinishBook()
    {
        EventLog.Write("ui", new { button = "book-finish", pages = BookPageCount });
        if (_book is null) return;
        var doc = _book;
        _book = null;
        BookActive = false;
        BookPageCount = 0;
        _ = FinishDocumentAsync(doc);
    }

    private bool CanCancel() => IsScanning || BookActive;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        EventLog.Write("ui", new { button = "cancel", scanning = IsScanning, book = BookActive });
        if (IsScanning)
        {
            _scanCts?.Cancel();
            return;
        }
        if (_book is not null) Discard(_book);
        _book = null;
        BookActive = false;
        BookPageCount = 0;
        UpdateActivity();
    }

    [RelayCommand]
    private void ApplyName(DocumentItem? doc)
    {
        doc ??= Selected;
        if (doc is null) return;
        if (doc.NameDraft == doc.DisplayName) return;
        EventLog.Write("ui", new { button = "rename", doc.Id, name = doc.NameDraft });
        if (doc.Status == DocStatus.Done) RenameFile(doc);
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
            ShowError("Ordner lässt sich nicht öffnen: " + ex.Message);
        }
    }

    // ---- workflow ----

    private async Task StartScanAsync(ScanMode mode)
    {
        EventLog.Write("ui", new { button = mode.ToString().ToLowerInvariant(), paperInFeeder = PaperInFeeder, auto = AutoScan });
        if (IsScanning) return;
        ActivityIsError = false;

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
            doc = new DocumentItem { Id = _nextId++, Created = DateTime.Now, GenericName = generic, Mode = mode, DisplayName = generic, NameDraft = generic };
            try
            {
                doc.Ocr = new OcrSession(_settings);
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
                return;
            }
            WireOcr(doc);
            Documents.Insert(0, doc);
            Selected = doc;
            if (mode == ScanMode.Platen)
            {
                _book = doc;
                BookActive = true;
            }
        }

        IsScanning = true;
        doc.Status = DocStatus.Scanning;
        doc.RefreshInfo();
        UpdateActivity();
        _scanCts = new CancellationTokenSource();
        var dir = Path.Combine(AppPaths.WorkDir, $"{doc.GenericName}_{doc.Id}");
        try
        {
            var token = _scanCts.Token;
            var first = doc.Pages.Count + 1;
            var files = await Task.Run(() => _scanner.ScanAsync(mode, _settings, dir, first,
                (n, path) => _ui(() =>
                {
                    doc.Pages.Add(new PageItem { Number = n, ImagePath = path, State = PageState.Scanned });
                    doc.Ocr?.AddPage(n, path);
                    doc.RefreshInfo();
                    UpdateActivity();
                }), token));
            EventLog.Write("scan.done", new { doc.Id, mode = mode.ToString(), pages = files.Count });
            if (files.Count == 0) throw new InvalidOperationException("Der Drucker hat keine Seite geliefert.");
            if (mode == ScanMode.Platen)
            {
                BookPageCount = doc.Pages.Count;
            }
            else
            {
                IsScanning = false;
                _ = FinishDocumentAsync(doc);
            }
        }
        catch (Exception ex)
        {
            var cancelled = ex is OperationCanceledException;
            EventLog.Write(cancelled ? "scan.cancelled" : "scan.error", new { doc.Id, mode = mode.ToString(), type = ex.GetType().Name, ex.Message });
            if (mode == ScanMode.Platen && doc.Pages.Count > 0)
            {
                BookPageCount = doc.Pages.Count;
                if (!cancelled) ShowError(Friendly(ex));
            }
            else
            {
                Discard(doc);
                if (doc == _book) { _book = null; BookActive = false; BookPageCount = 0; }
                if (!cancelled) ShowError(Friendly(ex));
            }
            _ = _monitor.RefreshNowAsync();
        }
        finally
        {
            IsScanning = false;
            _scanCts?.Dispose();
            _scanCts = null;
            UpdateActivity();
        }
    }

    private void WireOcr(DocumentItem doc)
    {
        if (doc.Ocr is null) return;
        doc.Ocr.PageChecked += (n, blank) => _ui(() =>
        {
            if (blank && doc.Pages.FirstOrDefault(p => p.Number == n) is { } p) p.State = PageState.Blank;
            doc.RefreshInfo();
            UpdateActivity();
            if (blank && doc.Mode == ScanMode.Platen && doc == _book) _ = HandleBlankGlassPageAsync(doc, n);
        });
        doc.Ocr.PageRecognized += n => _ui(() =>
        {
            if (doc.Pages.FirstOrDefault(p => p.Number == n) is { } p) p.State = PageState.Recognized;
            doc.RefreshInfo();
            UpdateActivity();
        });
    }

    private async Task HandleBlankGlassPageAsync(DocumentItem doc, int number)
    {
        var choice = AskBlankGlassPage is null ? "drop" : await AskBlankGlassPage(number);
        EventLog.Write("ui", new { dialog = "blank-glass-page", number, choice });
        var page = doc.Pages.FirstOrDefault(p => p.Number == number);
        switch (choice)
        {
            case "keep":
                if (page is not null)
                {
                    page.State = PageState.Scanned;
                    doc.Ocr?.AddPage(number, page.ImagePath, force: true);
                }
                break;
            case "rescan":
            case "drop":
                doc.Ocr?.DropPage(number);
                if (page is not null) doc.Pages.Remove(page);
                BookPageCount = doc.Pages.Count;
                if (doc.Pages.Count == 0 && doc == _book)
                {
                    Discard(doc);
                    _book = null;
                    BookActive = false;
                }
                if (choice == "rescan" && ScanCommand.CanExecute(null)) await ScanCommand.ExecuteAsync(null);
                break;
        }
        doc.RefreshInfo();
        UpdateActivity();
    }

    private void Discard(DocumentItem doc)
    {
        doc.Ocr?.Dispose();
        doc.Ocr = null;
        Documents.Remove(doc);
        if (Selected == doc) Selected = Documents.FirstOrDefault();
        TryDeleteWork(doc);
    }

    private async Task FinishDocumentAsync(DocumentItem doc)
    {
        doc.Status = DocStatus.Ocr;
        doc.RefreshInfo();
        UpdateActivity();
        string outPdf;
        try
        {
            Directory.CreateDirectory(_settings.OutputFolder);
            outPdf = DocumentNaming.Unique(_settings.OutputFolder, doc.GenericName);
        }
        catch (Exception ex)
        {
            doc.Status = DocStatus.Failed;
            doc.Info = "Ablage nicht erreichbar";
            ShowError("Ablage nicht erreichbar: " + ex.Message);
            return;
        }

        var session = doc.Ocr!;
        var result = await Task.Run(() => session.FinishAsync(outPdf, CancellationToken.None));
        session.Dispose();
        doc.Ocr = null;
        _ui(() =>
        {
            if (!result.Ok)
            {
                doc.Status = DocStatus.Failed;
                doc.Info = "Fehler";
                ShowError(result.Message ?? "Texterkennung fehlgeschlagen");
                UpdateActivity();
                return;
            }
            var typed = doc.NameDraft;
            doc.FilePath = outPdf;
            doc.DisplayName = Path.GetFileNameWithoutExtension(outPdf);
            doc.PdfPages = result.Pages;
            doc.Status = DocStatus.Done;
            doc.RefreshInfo();
            if (!string.IsNullOrWhiteSpace(typed) && typed != doc.GenericName && typed != doc.DisplayName)
                RenameFile(doc, typed);
            else
                doc.NameDraft = doc.DisplayName;
            EventLog.Write("doc.ready", doc.ToJson());
            UpdateActivity();
        });
    }

    /// <summary>The activity line: only while something is happening (or for an error).</summary>
    private void UpdateActivity()
    {
        if (ActivityIsError) { ActivityBusy = false; return; }
        ActivityBusy = true;
        static string Pg(int n) => n == 1 ? "1 Seite" : $"{n} Seiten";
        var scanning = Documents.FirstOrDefault(d => d.Status == DocStatus.Scanning && (IsScanning || d == _book));
        var ocr = Documents.Where(d => d.Status == DocStatus.Ocr).ToList();
        if (scanning is not null && IsScanning)
        {
            var text = scanning.Mode == ScanMode.Platen ? $"Scannt Seite {scanning.Scanned + 1} vom Glas" : scanning.Scanned == 0 ? "Scannt …" : $"Scannt · {Pg(scanning.Scanned)}";
            if (scanning.Recognized > 0) text += $" · Text auf {scanning.Recognized} erkannt";
            ActivityText = text;
        }
        else if (BookActive && _book is not null)
        {
            ActivityBusy = false;
            ActivityText = $"Seite {_book.Scanned} gescannt · nächste Vorlage auflegen";
        }
        else if (_glass && ocr.Count == 0)
        {
            ActivityBusy = false;
            ActivityText = "Vorlage mit der Schrift nach unten auf das Glas legen";
        }
        else if (ocr.Count > 0)
        {
            var d = ocr[0];
            ActivityText = $"Text wird erkannt · {d.Recognized} von {d.Content}";
        }
        else
        {
            ActivityBusy = false;
            ActivityText = "";
        }
    }

    private void ShowError(string message)
    {
        ActivityIsError = true;
        ActivityBusy = false;
        ActivityText = message;
    }

    [RelayCommand]
    private void DismissError()
    {
        ActivityIsError = false;
        UpdateActivity();
    }

    private static string Friendly(Exception ex)
    {
        var s = (ex.Message + " " + ex.InnerException?.Message).ToLowerInvariant();
        if (s.Contains("jam")) return "Papierstau. Papier vorsichtig herausziehen und neu einlegen.";
        if (s.Contains("no pages") || s.Contains("feeder empty")) return "Kein Papier im Einzug.";
        if (s.Contains("busy")) return "Der Drucker ist gerade beschäftigt. Gleich noch einmal versuchen.";
        return ex.Message;
    }

    private void RenameFile(DocumentItem doc, string? name = null)
    {
        name ??= doc.NameDraft;
        if (doc.FilePath is null || !File.Exists(doc.FilePath)) return;
        var baseName = DocumentNaming.FromUserName(doc.Created, name);
        if (baseName == doc.DisplayName) { doc.NameDraft = doc.DisplayName; return; }
        try
        {
            var target = DocumentNaming.Unique(Path.GetDirectoryName(doc.FilePath)!, baseName);
            File.Move(doc.FilePath, target);
            EventLog.Write("doc.renamed", new { doc.Id, from = doc.FilePath, to = target });
            doc.FilePath = target;
            doc.DisplayName = Path.GetFileNameWithoutExtension(target);
            doc.NameDraft = doc.DisplayName;
        }
        catch (Exception ex)
        {
            doc.NameDraft = doc.DisplayName;
            ShowError("Umbenennen ging nicht: " + ex.Message);
            EventLog.Write("error", new { where = "rename", doc.Id, ex.Message });
        }
    }

    private static void TryDeleteWork(DocumentItem doc)
    {
        try
        {
            var dir = Path.Combine(AppPaths.WorkDir, $"{doc.GenericName}_{doc.Id}");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch
        {
            // disposable
        }
    }

    /// <summary>Page images are kept for the session (preview); older work folders are removed at start.</summary>
    private static void CleanOldWork()
    {
        try
        {
            foreach (var d in new DirectoryInfo(AppPaths.WorkDir).GetDirectories().Where(d => d.LastWriteTime < DateTime.Now.AddDays(-1)))
                d.Delete(true);
        }
        catch
        {
            // disposable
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
                PaperInFeeder,
                IsScanning,
                ActivityText,
                ActivityIsError,
                AutoScan,
                duplex = _settings.Duplex,
                source = SourceIndex,
                BookActive,
                BookPageCount,
                OutputFolder,
                language = _settings.Language,
                color = _settings.Color,
                canScan = ScanCommand.CanExecute(null),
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
                    case "scan": Run(ScanCommand); break;
                    case "duplex": Run(ScanDuplexCommand); break;
                    case "simplex": Run(ScanSimplexCommand); break;
                    case "platen": Run(ScanPlatenCommand); break;
                    case "book-finish": FinishBookCommand.Execute(null); break;
                    case "cancel": CancelCommand.Execute(null); break;
                    case "auto-on": AutoScan = true; break;
                    case "auto-off": AutoScan = false; break;
                    case "sides-duplex": Duplex = true; break;
                    case "sides-simplex": Duplex = false; break;
                    case "source-glass": SourceIndex = 2; break;
                    case "select":
                        Selected = Documents.FirstOrDefault(d => args.TryGetValue("id", out var sid) && d.Id.ToString() == sid) ?? Selected;
                        break;
                    case "rename":
                        var doc = Documents.FirstOrDefault(d => args.TryGetValue("id", out var id) && d.Id.ToString() == id) ?? Selected;
                        if (doc is null || !args.TryGetValue("name", out var name)) throw new ArgumentException("rename needs id and name");
                        doc.NameDraft = name;
                        ApplyName(doc);
                        break;
                    case "show": ShowRequested?.Invoke(); break;
                    case "quit":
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

        static void Run(IAsyncRelayCommand c)
        {
            if (!c.CanExecute(null)) throw new InvalidOperationException("not possible right now (button disabled)");
            _ = c.ExecuteAsync(null);
        }
    }

    /// <summary>Asked when a glass page came out blank. Returns "rescan", "keep" or "drop".</summary>
    public Func<int, Task<string>>? AskBlankGlassPage { get; set; }

    public event Action? ShowRequested;
    public event Action? QuitRequested;

    public void Dispose()
    {
        _scanCts?.Cancel();
        foreach (var d in Documents) d.Ocr?.Dispose();
        _monitor.Dispose();
        _scanner.Dispose();
    }
}
