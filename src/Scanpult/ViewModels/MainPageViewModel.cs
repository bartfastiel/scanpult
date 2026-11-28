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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    public partial DocStatus Status { get; set; } = DocStatus.Scanning;

    [ObservableProperty] public partial string Info { get; set; } = "";
    [ObservableProperty] public partial string? FilePath { get; set; }
    [ObservableProperty] public partial string NameDraft { get; set; } = "";
    [ObservableProperty] public partial string DisplayName { get; set; } = "";
    [ObservableProperty] public partial int PdfPages { get; set; }

    public bool IsBusy => Status is DocStatus.Scanning or DocStatus.Ocr;

    /// <summary>Dates found in the text, best first (null = not analysed yet).</summary>
    [ObservableProperty] public partial IReadOnlyList<DateCandidate>? Dates { get; set; }

    /// <summary>The date used at the start of the file name (null = scan date).</summary>
    [ObservableProperty] public partial DateCandidate? ChosenDate { get; set; }

    internal List<List<OcrWord>>? Words { get; set; }

    /// <summary>Scanned with this window (since the app was started).</summary>
    public bool ThisSession { get; init; }

    /// <summary>First older document right below this session's scans: a thin line above it.</summary>
    [ObservableProperty] public partial bool SeparatorAbove { get; set; }

    /// <summary>The recognized text looks like nonsense (e.g. handwriting).</summary>
    [ObservableProperty] public partial bool TextDoubtful { get; set; }

    /// <summary>Name of an earlier scan with nearly the same first page (likely scanned twice).</summary>
    [ObservableProperty] public partial string? SimilarTo { get; set; }

    /// <summary>Bumped when the PDF was rewritten (pages rotated, removed, reordered).</summary>
    [ObservableProperty] public partial int Revision { get; set; }

    internal OcrSession? Ocr { get; set; }

    public int Scanned => Pages.Count;
    public int Blank => Pages.Count(p => p.State == PageState.Blank);
    public int Recognized => Pages.Count(p => p.State == PageState.Recognized);
    public int Content => Scanned - Blank;

    /// <summary>The list shows only when; progress lives in the status line.</summary>
    public static string When(DateTime t) => t.Date == DateTime.Today ? $"heute {t:HH:mm}" : t.Date == DateTime.Today.AddDays(-1) ? $"gestern {t:HH:mm}" : $"{t:dd.MM.yyyy}";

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
    private bool _glass;
    private int _errorGeneration;

    public ObservableCollection<DocumentItem> Documents { get; } = [];

    /// <summary>Puts the thin line between this session's scans and the older documents (none before the first scan).</summary>
    private void RefreshSeparator()
    {
        var hasSession = Documents.Any(d => d.ThisSession);
        var first = hasSession ? Documents.FirstOrDefault(d => !d.ThisSession) : null;
        foreach (var d in Documents) d.SeparatorAbove = d == first;
    }

    [ObservableProperty] public partial DocumentItem? Selected { get; set; }

    /// <summary>Delete / text menu: only for a finished, selected document.</summary>
    public bool SelectedIsDone => Selected?.Status == DocStatus.Done;

    private DocumentItem? _watched;

    partial void OnSelectedChanged(DocumentItem? oldValue, DocumentItem? newValue)
    {
        // leaving a document with a typed name: save it for that document
        if (oldValue is { Status: DocStatus.Done } old && old.NameDraft != old.DisplayName && !string.IsNullOrWhiteSpace(old.NameDraft))
            ApplyName(old);
    }

    partial void OnSelectedChanged(DocumentItem? value)
    {
        if (_watched is not null) _watched.PropertyChanged -= OnSelectedDocChanged;
        _watched = value;
        if (_watched is not null) _watched.PropertyChanged += OnSelectedDocChanged;
        OnPropertyChanged(nameof(SelectedIsDone));
        // older documents: show date frames (no automatic rename)
        if (value is { Status: DocStatus.Done, Dates: null }) _ = AnalyzeAsync(value, applyBest: false);
    }

    private void OnSelectedDocChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentItem.Status)) OnPropertyChanged(nameof(SelectedIsDone));
    }

    // ---- device ----
    [ObservableProperty] public partial string DeviceSummary { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(StatusIsProblem), nameof(WaitingForPaper), nameof(ShowScanButton))]
    public partial bool DeviceProblem { get; set; }


    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WaitingForPaper))]
    public partial bool NetworkReachable { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InkLow), nameof(InkLowText), nameof(InkLowColor))]
    public partial IReadOnlyList<InkLevel> Ink { get; set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(ScanDuplexCommand), nameof(ScanSimplexCommand))]
    [NotifyPropertyChangedFor(nameof(WaitingForPaper), nameof(ShowScanButton))]
    public partial bool PaperInFeeder { get; set; }

    /// <summary>A cartridge is nearly empty: the only ink state shown outside the settings.</summary>
    public bool InkLow => Ink.Any(i => i.Percent <= 10);

    public string InkLowColor => Ink.Where(i => i.Percent <= 10).OrderBy(i => i.Percent).Select(i => i.Color).FirstOrDefault() ?? "";

    public string InkLowText => string.Join(", ", Ink.Where(i => i.Percent <= 10).Select(i => ColorName(i.Color))) + " fast leer";

    public static string ColorName(string c) => c switch { "BK" => "Schwarz", "C" => "Cyan", "M" => "Magenta", "Y" => "Gelb", _ => c };

    // ---- activity / status line ----
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(ScanDuplexCommand), nameof(ScanSimplexCommand), nameof(ScanPlatenCommand), nameof(FinishBookCommand), nameof(CancelCommand), nameof(DiscardBookCommand))]
    [NotifyPropertyChangedFor(nameof(ShowScanButton), nameof(WaitingForPaper), nameof(CanChangeSource))]
    public partial bool IsScanning { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial string ActivityText { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusIsProblem))]
    public partial bool ActivityIsError { get; set; }

    [ObservableProperty] public partial bool ActivityBusy { get; set; }

    /// <summary>A neutral, short-lived message (partial success); not red.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusIsProblem))]
    public partial bool ActivityIsNotice { get; set; }

    /// <summary>One status line: a device problem wins, otherwise what is happening (or nothing).</summary>
    public string StatusText => DeviceProblem && !string.IsNullOrEmpty(DeviceSummary) ? DeviceSummary : ActivityText;

    public bool StatusIsProblem => DeviceProblem || (ActivityIsError && !ActivityIsNotice);

    /// <summary>The last glass page came out blank; the status line asks "Nochmal scannen" / "Behalten".</summary>
    [ObservableProperty] public partial bool BlankPrompt { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FinishBookCommand), nameof(ScanCommand), nameof(ScanDuplexCommand), nameof(ScanSimplexCommand), nameof(CancelCommand), nameof(DiscardBookCommand))]
    [NotifyPropertyChangedFor(nameof(CanChangeSource), nameof(CanToggleAuto))]
    public partial bool BookActive { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FinishBookCommand))]
    public partial int BookPageCount { get; set; }

    /// <summary>Source and scan settings are locked while a scan or a glass document is open.</summary>
    public bool CanChangeSource => !IsScanning && !BookActive;

    // ---- auto mode ----
    /// <summary>
    /// Scan as soon as paper is in the feeder. Never persisted: off at start and after every source switch, so nothing
    /// starts scanning without a fresh user action.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowScanButton), nameof(WaitingForPaper), nameof(AutoDuplexOn), nameof(AutoSimplexOn))]
    public partial bool AutoScan { get; set; }

    /// <summary>The ⟳ part of "Beidseitig" is latched.</summary>
    public bool AutoDuplexOn => AutoScan && _settings.Duplex;

    /// <summary>The ⟳ part of "Einseitig" is latched.</summary>
    public bool AutoSimplexOn => AutoScan && !_settings.Duplex;

    /// <summary>⟳ next to Beidseitig/Einseitig: latch auto mode with these sides; again = off; the other ⟳ switches sides (no scan).</summary>
    public void ToggleAuto(bool duplex)
    {
        if (!CanToggleAuto) return;
        if (AutoScan && _settings.Duplex == duplex)
        {
            AutoScan = false;
            return;
        }
        var switching = AutoScan;
        _settings.Duplex = duplex;
        _settings.Save();
        OnPropertyChanged(nameof(Duplex));
        OnPropertyChanged(nameof(AutoDuplexOn));
        OnPropertyChanged(nameof(AutoSimplexOn));
        if (switching)
        {
            EventLog.Write("ui", new { setting = "autoSides", duplex });
            UpdateActivity();
        }
        else
        {
            AutoScan = true;
        }
    }

    partial void OnAutoScanChanged(bool value)
    {
        EventLog.Write("ui", new { setting = "autoScan", value });
        _monitor.FastPoll = value;
        if (!value) _autoGeneration++;
        UpdateActivity();
        if (value && PaperInFeeder && !IsScanning) ScheduleAutoScan();
    }

    public bool CanToggleAuto => !BookActive && !CloseWhenIdle;

    private bool AutoActive => AutoScan && !_glass;

    /// <summary>The scan button is shown unless auto mode is idle and doing the job (or about to).</summary>
    public bool ShowScanButton => !IsScanning;

    /// <summary>Auto mode is on, the printer is fine and the feeder is empty.</summary>
    public bool WaitingForPaper => !IsScanning && AutoActive && NetworkReachable && !DeviceProblem && !PaperInFeeder;

    // ---- persisted settings ----

    /// <summary>0 = Beidseitig (Einzug), 1 = Einseitig (Einzug), 2 = Vom Glas.</summary>
    public int SourceIndex
    {
        get => _glass ? 2 : _settings.Duplex ? 0 : 1;
        set
        {
            if (value == SourceIndex || !CanChangeSource) return;
            AutoScan = false;
            _glass = value == 2;
            if (value < 2) _settings.Duplex = value == 0;
            _settings.Save();
            EventLog.Write("ui", new { setting = "source", value = value switch { 0 => "duplex", 1 => "simplex", _ => "glass" } });
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsGlass));
            OnPropertyChanged(nameof(CanToggleAuto));
            OnPropertyChanged(nameof(ShowScanButton));
            OnPropertyChanged(nameof(WaitingForPaper));
            ScanCommand.NotifyCanExecuteChanged();
            UpdateActivity();
        }
    }

    public bool IsGlass => _glass;

    public bool Duplex
    {
        get => _settings.Duplex;
        set
        {
            if (value == _settings.Duplex) return;
            _settings.Duplex = value;
            _settings.Save();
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
        get => _settings.Language switch { "deu" => 1, "eng" => 2, "none" => 3, _ => 0 };
        set
        {
            var lang = value switch { 1 => "deu", 2 => "eng", 3 => "none", _ => "auto" };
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

    /// <summary>0 = Klein (150 dpi), 1 = Normal (300 dpi), 2 = Fein (600 dpi).</summary>
    public int QualityIndex
    {
        get => _settings.Dpi switch { <= 200 => 0, >= 600 => 2, _ => 1 };
        set
        {
            var dpi = value switch { 0 => 150, 2 => 600, _ => 300 };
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

    public double ListWidth
    {
        get => _settings.ListWidth;
        set
        {
            if (Math.Abs(value - _settings.ListWidth) < 0.5) return;
            _settings.ListWidth = value;
            _settings.Save();
        }
    }

    public string PrinterHost => _settings.PrinterHost;
    public int ControlPort => _settings.ControlPort;
    internal Settings Settings => _settings;

    /// <summary>Close was requested while work was pending: finish it, then quit.</summary>
    public bool CloseWhenIdle { get; private set; }

    /// <summary>The window is shown again (second start): closing is called off.</summary>
    public void CancelDeferredClose()
    {
        if (!CloseWhenIdle) return;
        CloseWhenIdle = false;
        EventLog.Write("app.close-cancelled");
        ScanCommand.NotifyCanExecuteChanged();
        ScanPlatenCommand.NotifyCanExecuteChanged();
        UpdateActivity();
    }

    public bool HasPendingWork => IsScanning || BookActive || Documents.Any(d => d.Status == DocStatus.Ocr);

    public MainPageViewModel(Action<Action> ui)
    {
        _ui = ui;
        Documents.CollectionChanged += (_, _) => RefreshSeparator();
        Directory.CreateDirectory(AppPaths.WorkDir);
        CleanOldWork();
        _monitor = new DeviceMonitor(() => _settings.PrinterHost);
        _monitor.Changed += s => _ui(() => ApplyDevice(s));
        _ = FindPrinterAsync(initial: true);
        _monitor.Start();
        LoadRecentDocuments();
    }

    private bool _firstDeviceState = true;

    private bool _searching;
    private DateTime _lastSearch = DateTime.MinValue;

    /// <summary>
    /// Finds the scanner on the network and remembers its address. Runs at start without a known address and again
    /// when the known address stops answering (the router may have given the device a new one).
    /// </summary>
    private async Task FindPrinterAsync(bool initial)
    {
        if (_searching || (!initial && DateTime.Now - _lastSearch < TimeSpan.FromMinutes(1))) return;
        if (initial && !string.IsNullOrWhiteSpace(_settings.PrinterHost)) return;
        _searching = true;
        _lastSearch = DateTime.Now;
        if (string.IsNullOrWhiteSpace(_settings.PrinterHost)) _ui(() => DeviceSummary = "Sucht den Drucker …");
        try
        {
            var (_, host) = await Task.Run(() => _scanner.DiscoverAsync(_settings.PrinterHost, CancellationToken.None));
            if (!string.IsNullOrWhiteSpace(host) && host != _settings.PrinterHost)
            {
                _settings.PrinterHost = host;
                _settings.Save();
                _scanner.Forget();
                EventLog.Write("printer.found", new { changed = true });
            }
            _ = _monitor.RefreshNowAsync();
        }
        catch (Exception ex)
        {
            EventLog.Write("printer.not-found", new { ex.Message });
            _ui(() => DeviceSummary = "Kein Drucker im Netz gefunden");
        }
        finally
        {
            _searching = false;
        }
    }

    private int _unreachable;

    private void ApplyDevice(DeviceState s)
    {
        _unreachable = s.NetworkReachable ? 0 : _unreachable + 1;
        if (_unreachable >= 10) _ = FindPrinterAsync(initial: false); // ~30 s without answer: look again
        // paper that is already in the feeder when the app starts does not count as "just inserted"
        var paperArrived = s.PaperInFeeder && !PaperInFeeder && !_firstDeviceState;
        _firstDeviceState = false;
        var problemSolved = DeviceProblem && !(s.IsProblem || !s.NetworkReachable);
        DeviceSummary = s.Summary;
        DeviceProblem = s.IsProblem || !s.NetworkReachable;
        NetworkReachable = s.NetworkReachable;
        PaperInFeeder = s.PaperInFeeder;
        Ink = s.Ink;
        OnPropertyChanged(nameof(StatusText));
        ScanPlatenCommand.NotifyCanExecuteChanged();
        ScanCommand.NotifyCanExecuteChanged();
        ScanDuplexCommand.NotifyCanExecuteChanged();
        ScanSimplexCommand.NotifyCanExecuteChanged();
        if (problemSolved || (paperArrived && ActivityIsError)) DismissError();
        if (paperArrived && AutoActive && !IsScanning) ScheduleAutoScan();
    }

    private void ScheduleAutoScan()
    {
        var generation = ++_autoGeneration;
        ActivityBusy = true;
        ActivityText = "Scannt gleich …";
        // a short moment for the feeder to settle
        _ = Task.Delay(TimeSpan.FromSeconds(0.5)).ContinueWith(_ => _ui(() =>
        {
            if (generation != _autoGeneration) return;
            if (!AutoActive || IsScanning || !PaperInFeeder || BookActive || DeviceProblem || CloseWhenIdle)
            {
                UpdateActivity();
                return;
            }
            EventLog.Write("auto.scan", new { duplex = Duplex });
            _ = StartScanAsync(Duplex ? ScanMode.Duplex : ScanMode.Simplex);
        }));
    }

    private void LoadRecentDocuments()
    {
        try
        {
            if (!Directory.Exists(_settings.OutputFolder)) return;
            foreach (var f in new DirectoryInfo(_settings.OutputFolder).GetFiles("*.pdf").OrderByDescending(f => f.LastWriteTime).Take(20).Reverse())
            {
                var name = Path.GetFileNameWithoutExtension(f.Name);
                Documents.Insert(0, new DocumentItem
                {
                    Id = _nextId++, Created = f.LastWriteTime, GenericName = name, Mode = ScanMode.Duplex,
                    Status = DocStatus.Done, FilePath = f.FullName, DisplayName = name, NameDraft = name,
                    Info = DocumentItem.When(f.LastWriteTime),
                });
            }
            // nothing is opened at start: the preview stays calm, the eye goes to the buttons
        }
        catch (Exception ex)
        {
            EventLog.Write("error", new { where = "loadRecent", ex.Message });
        }
    }

    public void ReloadDocuments()
    {
        var busy = Documents.Where(d => d.IsBusy).ToList();
        Documents.Clear();
        LoadRecentDocuments();
        foreach (var d in busy) Documents.Insert(0, d);
    }

    // ---- commands ----

    private bool CanScanFeeder() => !IsScanning && !BookActive && PaperInFeeder && !DeviceProblem && !CloseWhenIdle;

    private bool CanScanSelected() => _glass ? CanScanPlaten() : CanScanFeeder();

    /// <summary>Scan with the selected source; on the glass every press adds one page to the open document.</summary>
    [RelayCommand(CanExecute = nameof(CanScanSelected))]
    private Task Scan()
    {
        if (AutoScan) AutoScan = false; // a single scan ends auto mode
        return BlankPrompt ? RescanBlank() : _glass ? StartScanAsync(ScanMode.Platen) : StartScanAsync(Duplex ? ScanMode.Duplex : ScanMode.Simplex);
    }

    /// <summary>Big part of "Beidseitig": scan once (ends auto mode).</summary>
    [RelayCommand(CanExecute = nameof(CanScanFeeder))]
    private Task ScanDuplex()
    {
        if (AutoScan) AutoScan = false;
        return StartScanAsync(ScanMode.Duplex);
    }

    /// <summary>Big part of "Einseitig": scan once (ends auto mode).</summary>
    [RelayCommand(CanExecute = nameof(CanScanFeeder))]
    private Task ScanSimplex()
    {
        if (AutoScan) AutoScan = false;
        return StartScanAsync(ScanMode.Simplex);
    }

    private bool CanScanPlaten() => !IsScanning && NetworkReachable && !CloseWhenIdle;

    /// <summary>"Vom Glas" / "Weiterscannen" / "Nochmal scannen".</summary>
    [RelayCommand(CanExecute = nameof(CanScanPlaten))]
    private Task ScanPlaten()
    {
        if (BlankPrompt) DropBlankPage();
        return StartScanAsync(ScanMode.Platen);
    }

    private bool CanFinishBook() => !IsScanning && BookActive && BookPageCount > 0;

    [RelayCommand(CanExecute = nameof(CanFinishBook))]
    private void FinishBook()
    {
        EventLog.Write("ui", new { button = "book-finish", pages = BookPageCount });
        if (_book is null) return;
        if (BlankPrompt) DropBlankPage();
        var doc = _book;
        _book = null;
        BookActive = false;
        BookPageCount = 0;
        if (doc.Pages.Count == 0) { Discard(doc); UpdateActivity(); return; }
        _ = FinishDocumentAsync(doc);
    }

    private bool CanCancel() => IsScanning;

    /// <summary>Stops the running scan.</summary>
    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        EventLog.Write("ui", new { button = "cancel" });
        _scanCts?.Cancel();
    }

    private bool CanDiscardBook() => BookActive && !IsScanning;

    /// <summary>Throws away the open glass document (asked for confirmation in the view).</summary>
    [RelayCommand(CanExecute = nameof(CanDiscardBook))]
    private void DiscardBook()
    {
        EventLog.Write("ui", new { button = "book-discard", pages = BookPageCount });
        if (_book is not null) Discard(_book);
        _book = null;
        BookActive = false;
        BookPageCount = 0;
        BlankPrompt = false;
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
            ShowError("Ablage nicht erreichbar", ex);
        }
    }

    // ---- delete document, edit pages ----

    /// <summary>Moves the document to the Windows recycle bin.</summary>
    public void DeleteDocument(DocumentItem doc)
    {
        if (doc.IsBusy) return;
        try
        {
            if (doc.FilePath is { } path && File.Exists(path)) FileOps.MoveToRecycleBin(path);
            EventLog.Write("doc.deleted", new { doc.Id, doc.FilePath });
            var index = Documents.IndexOf(doc);
            Documents.Remove(doc);
            Selected = Documents.Count == 0 ? null : Documents[Math.Min(index, Documents.Count - 1)];
        }
        catch (Exception ex)
        {
            ShowError("Löschen fehlgeschlagen", ex);
        }
    }

    /// <summary>Rewrites the PDF with the given page list (original page index, rotation); the text layer stays.</summary>
    public async Task EditPagesAsync(DocumentItem doc, List<(int page, int rotate)> ops)
    {
        if (doc.Status != DocStatus.Done || doc.FilePath is not { } path) return;
        EventLog.Write("doc.edit", new { doc.Id, ops = ops.Select(o => $"{o.page}:{o.rotate}") });
        try
        {
            await FileOps.EditPdfAsync(_settings, path, ops);
            doc.Dates = null;
            doc.Words = null;
            doc.ChosenDate = null;
            doc.Revision++;
            _ = AnalyzeAsync(doc, applyBest: false);
        }
        catch (Exception ex)
        {
            ShowError("Seiten ändern fehlgeschlagen", ex);
            doc.Revision++;
        }
    }

    // ---- blank glass page ----

    [RelayCommand]
    private Task RescanBlank()
    {
        EventLog.Write("ui", new { button = "blank-rescan" });
        DropBlankPage();
        return CanScanPlaten() ? StartScanAsync(ScanMode.Platen) : Task.CompletedTask;
    }

    [RelayCommand]
    private void KeepBlank()
    {
        EventLog.Write("ui", new { button = "blank-keep" });
        BlankPrompt = false;
        if (_book?.Pages.LastOrDefault() is { } page)
        {
            page.State = PageState.Scanned;
            _book.Ocr?.AddPage(page.Number, page.ImagePath, force: true);
        }
        UpdateActivity();
    }

    private void DropBlankPage()
    {
        BlankPrompt = false;
        if (_book?.Pages.LastOrDefault() is { State: PageState.Blank } page)
        {
            _book.Ocr?.DropPage(page.Number);
            _book.Pages.Remove(page);
            BookPageCount = _book.Pages.Count;
        }
    }

    // ---- workflow ----

    private async Task StartScanAsync(ScanMode mode)
    {
        EventLog.Write("ui", new { button = mode.ToString().ToLowerInvariant(), paperInFeeder = PaperInFeeder, auto = AutoScan });
        if (IsScanning) return;
        if (BlankPrompt) DropBlankPage(); // "Nächste Seite" while asked: the blank page is left out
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
            doc = new DocumentItem { Id = _nextId++, Created = DateTime.Now, GenericName = generic, Mode = mode, DisplayName = generic, NameDraft = generic, Info = DocumentItem.When(DateTime.Now), ThisSession = true };
            try
            {
                doc.Ocr = new OcrSession(_settings);
            }
            catch (Exception ex)
            {
                ShowError("Texterkennung startet nicht", ex);
                return;
            }
            WireOcr(doc);
            Documents.Insert(0, doc);
            if (mode == ScanMode.Platen)
            {
                _book = doc;
                BookActive = true;
            }
        }

        IsScanning = true;
        doc.Status = DocStatus.Scanning;
        UpdateActivity();
        _scanCts = new CancellationTokenSource();
        var dir = Path.Combine(AppPaths.WorkDir, $"{doc.GenericName}_{doc.Id}");
        try
        {
            var token = _scanCts.Token;
            var first = doc.Pages.Count + 1;
            var files = await Task.Run(() => _scanner.ScanAsync(mode, _settings, dir, first,
                (n, path) =>
                {
                    // glass pages are checked right away, before "Nächste Seite" is possible again
                    var blank = mode == ScanMode.Platen && _settings.RemoveBlankPages && ImageCheck.IsBlank(path);
                    _ui(() =>
                    {
                        doc.Pages.Add(new PageItem { Number = n, ImagePath = path, State = blank ? PageState.Blank : PageState.Scanned });
                        // switch the preview with the first page, unless a name is being typed for the shown document
                        if (doc.Pages.Count == 1 && Selected != doc && (Selected is null || Selected.NameDraft == Selected.DisplayName)) Selected = doc;
                        if (blank) BlankPrompt = true;
                        else doc.Ocr?.AddPage(n, path, force: mode == ScanMode.Platen);
                        UpdateActivity();
                    });
                }, token));
            EventLog.Write("scan.done", new { doc.Id, mode = mode.ToString(), pages = files.Count });
            if (files.Count == 0) throw new InvalidOperationException("no pages");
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
            }
            else
            {
                Discard(doc);
                if (doc == _book) { _book = null; BookActive = false; BookPageCount = 0; }
            }
            if (!cancelled) ShowError(ScanFailure(ex), ex);
            _ = _monitor.RefreshNowAsync();
        }
        finally
        {
            IsScanning = false;
            _scanCts?.Dispose();
            _scanCts = null;
            UpdateActivity();
            CheckCloseWhenIdle();
        }
    }

    private void WireOcr(DocumentItem doc)
    {
        if (doc.Ocr is null) return;
        doc.Ocr.PageChecked += (n, blank) => _ui(() =>
        {
            if (blank && doc.Mode != ScanMode.Platen && doc.Pages.FirstOrDefault(p => p.Number == n) is { } p) p.State = PageState.Blank;
            UpdateActivity();
        });
        doc.Ocr.PageRecognized += n => _ui(() =>
        {
            if (doc.Pages.FirstOrDefault(p => p.Number == n) is { } p) p.State = PageState.Recognized;
            UpdateActivity();
        });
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
            ShowError("Ablage nicht erreichbar", ex);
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
                if (result.Message == "allblank")
                {
                    Discard(doc);
                    ShowError("Nur leere Seiten", null, notice: true);
                }
                else
                {
                    doc.Status = DocStatus.Failed;
                    doc.Info = "nicht gespeichert";
                    ShowError("Nicht gespeichert", new InvalidOperationException(result.Message));
                }
                UpdateActivity();
                CheckCloseWhenIdle();
                return;
            }
            var typed = doc.NameDraft;
            doc.FilePath = outPdf;
            doc.DisplayName = Path.GetFileNameWithoutExtension(outPdf);
            doc.PdfPages = result.Pages;
            doc.Status = DocStatus.Done;
            if (!string.IsNullOrWhiteSpace(typed) && typed != doc.GenericName && typed != doc.DisplayName)
                RenameFile(doc, typed);
            else
                doc.NameDraft = doc.DisplayName;
            if (result.WithoutText > 0)
            {
                var note = result.WithoutText == 1 ? "1 Seite ohne Text" : $"{result.WithoutText} Seiten ohne Text";
                doc.Info = $"{doc.Info} · {note}";
                ShowError(note, null, notice: true);
            }
            EventLog.Write("doc.ready", doc.ToJson());
            UpdateActivity();
            CheckCloseWhenIdle();
            _ = AnalyzeTodayAsync().ContinueWith(_ => AnalyzeAsync(doc, applyBest: true));
        });
    }

    private static readonly System.Text.RegularExpressions.Regex LeadingDate = new(@"^\d{4}-\d{2}-\d{2}");
    private static readonly System.Text.RegularExpressions.Regex GenericName = new(@"^\d{4}-\d{2}-\d{2}_\d{4}( \(\d+\))?$");

    /// <summary>Reads the recognized words, finds dates; for new documents the best date goes into the file name.</summary>
    public async Task AnalyzeAsync(DocumentItem doc, bool applyBest)
    {
        if (doc.FilePath is not { } pdf || doc.Dates is not null) return;
        try
        {
            var words = await Task.Run(() => OcrSession.ReadWordsAsync(_settings, pdf, CancellationToken.None));
            var dates = DateFinder.Find(words, doc.Created);
            _ui(() =>
            {
                doc.Words = words;
                doc.Dates = dates;
                MarkSimilar(doc);
                doc.TextDoubtful = LooksLikeNonsense(words);
                if (doc.TextDoubtful && applyBest) ShowError("Text unleserlich?", null, notice: true);
                EventLog.Write("doc.dates", new { doc.Id, found = dates.Take(5).Select(d => new { date = d.Date.ToString("yyyy-MM-dd"), d.Text, score = Math.Round(d.Score, 1) }) });
                // only for a fresh document whose name nobody has touched yet
                if (applyBest && dates.Count > 0 && dates[0].Score >= 2 && GenericName.IsMatch(doc.DisplayName) && doc.NameDraft == doc.DisplayName)
                    ChooseDate(doc, dates[0]);
            });
        }
        catch (Exception ex)
        {
            EventLog.Write("error", new { where = "dates", ex.Message });
        }
    }

    /// <summary>Compares the first page with other scans of the same day; very similar text means "scanned twice".</summary>
    private void MarkSimilar(DocumentItem doc)
    {
        if (doc.Words is not { Count: > 0 } words) return;
        var mine = WordSet(words[0]);
        if (mine.Count < 8) return;
        foreach (var other in Documents)
        {
            if (other == doc || other.Words is not { Count: > 0 } ow || Math.Abs((other.Created - doc.Created).TotalHours) > 24) continue;
            var theirs = WordSet(ow[0]);
            if (theirs.Count < 8) continue;
            var jaccard = (double)mine.Intersect(theirs).Count() / mine.Union(theirs).Count();
            if (jaccard < 0.6) continue;
            var (newer, older) = doc.Created >= other.Created ? (doc, other) : (other, doc);
            newer.SimilarTo = older.DisplayName;
            EventLog.Write("doc.similar", new { newer = newer.Id, older = older.Id, jaccard = Math.Round(jaccard, 2) });
        }
    }

    /// <summary>Handwriting turns into letter salad: few tokens look like words (letters only, a vowel, sane casing).</summary>
    private static bool LooksLikeNonsense(List<List<OcrWord>> pages)
    {
        var tokens = pages.SelectMany(p => p).Select(w => w.Text.Trim('.', ',', ':', ';', '!', '?', '"', '„', '“', '(', ')')).Where(t => t.Length >= 3).ToList();
        if (tokens.Count < 12) return false;
        static bool Wordish(string t)
        {
            if (t.Any(char.IsDigit)) return true; // numbers, dates, amounts are fine
            if (!t.All(c => char.IsLetter(c) || c == '-')) return false;
            if (!t.Any(c => "aeiouäöüyAEIOUÄÖÜY".Contains(c))) return false;
            var upperInside = t.Skip(1).Count(char.IsUpper);
            return upperInside == 0 || upperInside == t.Length - 1; // "Haus" or "GMBH", not "hAuS"
        }
        return tokens.Count(Wordish) / (double)tokens.Count < 0.55;
    }

    /// <summary>"Neu erkennen" in another language, or "Ohne Text" (null): the PDF is rebuilt from its page images.</summary>
    public async Task RedoTextAsync(DocumentItem doc, string? lang)
    {
        if (doc.Status != DocStatus.Done || doc.FilePath is not { } path) return;
        EventLog.Write("ui", new { action = lang is null ? "text-remove" : "text-redo", doc.Id, lang });
        ActivityIsError = false;
        ActivityBusy = true;
        ActivityText = lang is null ? "Entfernt den Text …" : "Erkennt den Text neu …";
        try
        {
            if (lang is null) await FileOps.RunPipelineAsync(_settings, TimeSpan.FromMinutes(2), "--strip", path);
            else await FileOps.RunPipelineAsync(_settings, TimeSpan.FromMinutes(10), "--reocr", path, "--lang", lang);
            doc.Dates = null;
            doc.Words = null;
            doc.ChosenDate = null;
            doc.TextDoubtful = false;
            doc.Revision++;
            UpdateActivity();
            _ = AnalyzeAsync(doc, applyBest: false);
        }
        catch (Exception ex)
        {
            ShowError(lang is null ? "Text entfernen fehlgeschlagen" : "Texterkennung fehlgeschlagen", ex);
        }
    }

    private static HashSet<string> WordSet(List<OcrWord> page) =>
        page.Select(w => new string(w.Text.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant()).Where(t => t.Length >= 3).ToHashSet();

    /// <summary>After a new scan: make sure the other scans of today are analysed too, so duplicates can be found.</summary>
    private async Task AnalyzeTodayAsync()
    {
        foreach (var d in Documents.Where(d => d.Status == DocStatus.Done && d.Dates is null && d.Created.Date == DateTime.Today).Take(15).ToList())
            await AnalyzeAsync(d, applyBest: false);
    }

    private static readonly System.Text.RegularExpressions.Regex GenericSuffix = new(@"^_\d{4}( \(\d+\))?$");

    /// <summary>
    /// Use this date at the start of the file name; null = back to the scan date.
    /// Interactive (a click): the name becomes "yyyy-MM-dd " + the user's own text and is applied on Enter/leaving the box.
    /// Automatic (after a scan): the generic name keeps its number and the file is renamed right away.
    /// </summary>
    public void ChooseDate(DocumentItem doc, DateCandidate? date, bool interactive = false)
    {
        var d = (date?.Date ?? doc.Created).ToString("yyyy-MM-dd");
        doc.ChosenDate = date;
        EventLog.Write("ui", new { action = date is null ? "date-dismissed" : "date-chosen", doc.Id, date = d, interactive });
        if (interactive)
        {
            var rest = LeadingDate.IsMatch(doc.NameDraft) ? LeadingDate.Replace(doc.NameDraft, "", 1) : " " + doc.NameDraft;
            if (GenericSuffix.IsMatch(rest)) rest = "";
            doc.NameDraft = $"{d} {rest.TrimStart()}";
            return;
        }
        doc.NameDraft = LeadingDate.IsMatch(doc.NameDraft) ? LeadingDate.Replace(doc.NameDraft, d, 1) : $"{d} {doc.NameDraft}";
        if (doc.Status == DocStatus.Done) RenameFile(doc);
    }

    /// <summary>The status line: only while something happens (or for a short error).</summary>
    private void UpdateActivity()
    {
        var scanning = Documents.FirstOrDefault(d => d.Status == DocStatus.Scanning && IsScanning);
        var ocr = Documents.Where(d => d.Status == DocStatus.Ocr).ToList();
        string text;
        var busy = true;
        if (scanning is not null)
            text = scanning.Mode == ScanMode.Platen ? "Scannt …" : scanning.Scanned == 0 ? "Scannt …" : $"Scannt Seite {scanning.Scanned + 1} …";
        else if (BlankPrompt)
            (text, busy) = ("Seite leer", false);
        else if (ocr.Count > 0)
            text = $"Texterkennung {Math.Min(ocr[0].Recognized + 1, Math.Max(1, ocr[0].Content))} von {Math.Max(1, ocr[0].Content)}";
        else if (CloseWhenIdle)
            text = "Schließt gleich …";
        else if (WaitingForPaper)
            (text, busy) = (_settings.Duplex ? "Beidseitig ∞ · wartet auf Papier" : "Einseitig ∞ · wartet auf Papier", false);
        else
            (text, busy) = ("", false);

        // progress beats an old error; an error stays only while nothing else happens
        if (ActivityIsError && (busy || BlankPrompt)) { ActivityIsError = false; ActivityIsNotice = false; }
        if (ActivityIsError) return;
        ActivityBusy = busy;
        ActivityText = text;
    }

    private void ShowError(string message, Exception? ex, bool notice = false)
    {
        if (ex is not null) EventLog.Write("error", new { message, type = ex.GetType().Name, detail = ex.Message });
        var generation = ++_errorGeneration;
        ActivityIsNotice = notice;
        ActivityIsError = true;
        ActivityBusy = false;
        ActivityText = message;
        // errors fade out by themselves
        _ = Task.Delay(TimeSpan.FromSeconds(12)).ContinueWith(_ => _ui(() =>
        {
            if (generation == _errorGeneration && ActivityIsError) DismissError();
        }));
    }

    [RelayCommand]
    private void DismissError()
    {
        ActivityIsError = false;
        ActivityIsNotice = false;
        UpdateActivity();
    }

    private static string ScanFailure(Exception ex)
    {
        var s = (ex.Message + " " + ex.InnerException?.Message).ToLowerInvariant();
        if (s.Contains("jam")) return "Scan abgebrochen";
        if (s.Contains("no pages") || s.Contains("feeder empty")) return "Kein Papier im Einzug";
        if (s.Contains("busy")) return "Drucker beschäftigt";
        if (ex is TimeoutException) return "Drucker antwortet nicht";
        return "Scan fehlgeschlagen";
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
            ShowError("Umbenennen fehlgeschlagen", ex);
        }
    }

    // ---- closing ----

    /// <summary>Called when the window is about to close. Returns true if closing must wait for pending work.</summary>
    public bool DeferClose()
    {
        if (!HasPendingWork) return false;
        CloseWhenIdle = true;
        _autoGeneration++;
        ScanCommand.NotifyCanExecuteChanged();
        ScanPlatenCommand.NotifyCanExecuteChanged();
        EventLog.Write("app.close-deferred", new { IsScanning, BookActive, ocr = Documents.Count(d => d.Status == DocStatus.Ocr) });
        if (BookActive && !IsScanning)
        {
            if (BookPageCount > 0) FinishBook();
            else DiscardBook();
        }
        UpdateActivity();
        CheckCloseWhenIdle();
        return true;
    }

    private void CheckCloseWhenIdle()
    {
        if (!CloseWhenIdle) return;
        if (BookActive && !IsScanning) { if (BookPageCount > 0) FinishBook(); else DiscardBook(); }
        if (!HasPendingWork) QuitRequested?.Invoke();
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
                DeviceProblem,
                PaperInFeeder,
                IsScanning,
                StatusText,
                ActivityIsError,
                AutoScan,
                WaitingForPaper,
                ShowScanButton,
                BlankPrompt,
                duplex = _settings.Duplex,
                source = SourceIndex,
                BookActive,
                BookPageCount,
                OutputFolder,
                language = _settings.Language,
                color = _settings.Color,
                dpi = _settings.Dpi,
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
                    case "book-discard": DiscardBookCommand.Execute(null); break;
                    case "cancel": CancelCommand.Execute(null); break;
                    case "auto-on": AutoScan = true; break;
                    case "auto-off": AutoScan = false; break;
                    case "auto-duplex": ToggleAuto(true); break;
                    case "auto-simplex": ToggleAuto(false); break;
                    case "select":
                        Selected = Documents.FirstOrDefault(d => args.TryGetValue("id", out var sid) && d.Id.ToString() == sid) ?? Selected;
                        break;
                    case "rename":
                        var doc = Documents.FirstOrDefault(d => args.TryGetValue("id", out var id) && d.Id.ToString() == id) ?? Selected;
                        if (doc is null || !args.TryGetValue("name", out var name)) throw new ArgumentException("rename needs id and name");
                        doc.NameDraft = name;
                        ApplyName(doc);
                        break;
                    case "show": CancelDeferredClose(); ShowRequested?.Invoke(); break;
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
