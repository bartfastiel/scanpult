using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scanpult.Core;
using Scanpult.ViewModels;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Scanpult;

/// <summary>One page in the preview (thumbnail strip + big view).</summary>
public partial class PageView : ObservableObject
{
    public int Index { get; set; }
    /// <summary>Source: a scanned JPEG (while scanning) or a page of the finished PDF.</summary>
    public string? ImagePath { get; set; }
    public uint PdfPage { get; set; }
    [ObservableProperty] public partial ImageSource? Thumb { get; set; }
    [ObservableProperty] public partial string Label { get; set; } = "";
    [ObservableProperty] public partial double Dim { get; set; } = 1;
}

public sealed partial class MainPage : Page, INotifyPropertyChanged
{
    public MainPageViewModel ViewModel { get; }

    public ObservableCollection<PageView> PageViews { get; } = [];

    private ControlServer? _control;
    private DocumentItem? _doc;
    private PdfDocument? _pdf;
    private string? _pdfPath;
    private List<List<OcrWord>>? _words;
    private int _generation;
    private int _current = -1;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public int PageCount => PageViews.Count;

    public string PageLabel => PageViews.Count == 0 ? "" : $"{_current + 1} / {PageViews.Count}";

    public bool HasWords => _words is not null && _current >= 0 && _current < _words.Count && _words[_current].Count > 0;

    public MainPage()
    {
        ViewModel = new MainPageViewModel(a => DispatcherQueue.TryEnqueue(() => a()));
        InitializeComponent();
        AppTitleBar.Title = MainWindow.AppTitle;
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.ShowRequested += App.BringToFront;
        ViewModel.QuitRequested += App.Quit;
        PageViews.CollectionChanged += (_, _) => { Raise(nameof(PageCount)); Raise(nameof(PageLabel)); };
        PageScroller.SizeChanged += (_, _) => FitPage();
        ApplyListWidth(ViewModel.ListWidth);
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        App.Window.SetTitleBar(AppTitleBar);
        App.Window.AppWindow.Closing += (_, args) =>
        {
            // pending work (scan, open glass document, OCR) is finished first, then the app closes by itself
            if (ViewModel.DeferClose())
            {
                // finish in the background without a window; the app quits by itself when done
                args.Cancel = true;
                App.Window.AppWindow.Hide();
            }
        };
        _control = new ControlServer(ViewModel.ControlPort, ViewModel);
        if (!_control.TryStart() && ControlServer.TryShowExisting(ViewModel.ControlPort))
        {
            EventLog.Write("app.second-instance-exit");
            App.Quit();
            return;
        }
        App.Disposables.Add(_control);
        App.Disposables.Add(ViewModel);
        ShowDocument(ViewModel.Selected);
        UpdateFaderLinks();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainPageViewModel.WaitingForPaper) or nameof(MainPageViewModel.AutoScan) or nameof(MainPageViewModel.AutoDuplexOn)
            or nameof(MainPageViewModel.PaperInFeeder) or nameof(MainPageViewModel.IsScanning) or nameof(MainPageViewModel.DeviceProblem))
            UpdateAutoSpin();
        if (e.PropertyName == nameof(MainPageViewModel.BookActive))
            GlassButton.Style = ViewModel.BookActive ? (Style)Application.Current.Resources["AccentButtonStyle"] : (Style)Application.Current.Resources["DefaultButtonStyle"];
        if (e.PropertyName == nameof(MainPageViewModel.Selected)) ShowDocument(ViewModel.Selected);
    }

    // ---- preview ----

    private void ShowDocument(DocumentItem? doc)
    {
        if (_doc is not null)
        {
            _doc.PropertyChanged -= OnDocChanged;
            _doc.Pages.CollectionChanged -= OnDocPagesChanged;
            foreach (var p in _doc.Pages) p.PropertyChanged -= OnPageItemChanged;
        }
        var sameDoc = ReferenceEquals(_doc, doc);
        _doc = doc;
        if (!sameDoc)
        {
            FadeSlider.Value = 0; // a new document always starts on the scan
            PageScroller.ChangeView(0, 0, 1, true);
        }
        if (_doc is not null)
        {
            _doc.PropertyChanged += OnDocChanged;
            _doc.Pages.CollectionChanged += OnDocPagesChanged;
            foreach (var p in _doc.Pages) p.PropertyChanged += OnPageItemChanged;
        }
        Reload(keepPage: false);
    }

    private void OnDocChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DocumentItem.Dates) or nameof(DocumentItem.ChosenDate)) { LayoutDates(); return; }
        if (e.PropertyName is nameof(DocumentItem.Revision)) { _pdfPath = null; Reload(keepPage: true); return; }
        // after OCR the page images are swapped for the PDF pages; the current page stays
        if (e.PropertyName is nameof(DocumentItem.FilePath) || (e.PropertyName is nameof(DocumentItem.Status) && _doc?.Status == DocStatus.Done))
            Reload(keepPage: true);
    }

    private void OnDocPagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_doc is null || _doc.Status == DocStatus.Done) return;
        if (e.Action == NotifyCollectionChangedAction.Remove && e.OldItems is not null)
        {
            foreach (PageItem p in e.OldItems)
                if (PageViews.FirstOrDefault(v => v.ImagePath == p.ImagePath) is { } v) PageViews.Remove(v);
            ShowPage(Math.Min(_current, PageViews.Count - 1));
            return;
        }
        if (e.NewItems is null) return;
        foreach (PageItem p in e.NewItems)
        {
            p.PropertyChanged += OnPageItemChanged;
            var view = new PageView { Index = PageViews.Count, ImagePath = p.ImagePath, Label = $"{p.Number}", Dim = p.State == PageState.Blank ? 0.35 : 1 };
            PageViews.Add(view);
            _ = LoadThumbFromFileAsync(view, _generation);
            ShowPage(PageViews.Count - 1); // follow the scan
        }
    }

    private void OnPageItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not PageItem p || _doc?.Status == DocStatus.Done) return;
        if (PageViews.FirstOrDefault(v => v.ImagePath == p.ImagePath) is { } view) view.Dim = p.State == PageState.Blank ? 0.35 : 1;
    }

    private async void Reload(bool keepPage)
    {
        var keep = keepPage ? _current : -1;
        var generation = ++_generation;
        var doc = _doc;
        var views = new List<PageView>();

        if (doc is { Status: DocStatus.Done, FilePath: { } path } && File.Exists(path))
        {
            try
            {
                if (_pdfPath != path)
                {
                    var bytes = await File.ReadAllBytesAsync(path);
                    var mem = new InMemoryRandomAccessStream();
                    await mem.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(bytes));
                    mem.Seek(0);
                    _pdf = await PdfDocument.LoadFromStreamAsync(mem);
                    _pdfPath = path;
                }
                if (generation != _generation || _pdf is null) return;
                for (uint i = 0; i < _pdf.PageCount; i++)
                    views.Add(new PageView { Index = (int)i, PdfPage = i, Label = $"{i + 1}" });
            }
            catch (Exception ex)
            {
                EventLog.Write("error", new { where = "preview", ex.Message });
            }
        }
        else if (doc is not null)
        {
            foreach (var p in doc.Pages)
                views.Add(new PageView { Index = views.Count, ImagePath = p.ImagePath, Label = $"{p.Number}", Dim = p.State == PageState.Blank ? 0.35 : 1 });
        }
        if (generation != _generation) return;

        _words = null;
        PageViews.Clear();
        foreach (var v in views) PageViews.Add(v);
        OverlayCanvas.Children.Clear();
        if (PageViews.Count == 0)
        {
            _current = -1;
            PageImage.Source = null;
            Raise(nameof(PageLabel));
            Raise(nameof(HasWords));
            UpdateFaderLinks();
            return;
        }
        ShowPage(keep >= 0 ? Math.Min(keep, PageViews.Count - 1) : (doc?.Status == DocStatus.Done ? 0 : PageViews.Count - 1));

        foreach (var v in views)
        {
            if (generation != _generation) return;
            if (v.ImagePath is not null) await LoadThumbFromFileAsync(v, generation);
            else if (_pdf is not null) v.Thumb = await RenderPdfPageAsync(_pdf, v.PdfPage, 120);
        }
        if (doc?.Status == DocStatus.Done && doc.FilePath is { } pdfPath)
        {
            try
            {
                var words = await Task.Run(() => OcrSession.ReadWordsAsync(ViewModel.Settings, pdfPath, CancellationToken.None));
                if (generation != _generation) return;
                _words = words;
                Raise(nameof(HasWords));
                UpdateFaderLinks();
                LayoutOverlay();
            }
            catch (Exception ex)
            {
                EventLog.Write("error", new { where = "words", ex.Message });
            }
        }
    }

    private async Task LoadThumbFromFileAsync(PageView view, int generation)
    {
        try
        {
            var bmp = await LoadImageFileAsync(view.ImagePath!, 120);
            if (generation == _generation) view.Thumb = bmp;
        }
        catch
        {
            // file may still be written
        }
    }

    private static async Task<BitmapImage> LoadImageFileAsync(string path, int decodeWidth)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenReadAsync();
        var bmp = new BitmapImage { DecodePixelWidth = decodeWidth };
        await bmp.SetSourceAsync(stream);
        return bmp;
    }

    private static async Task<BitmapImage> RenderPdfPageAsync(PdfDocument pdf, uint index, uint width)
    {
        using var page = pdf.GetPage(index);
        using var stream = new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(stream, new PdfPageRenderOptions { DestinationWidth = width });
        var bmp = new BitmapImage();
        await bmp.SetSourceAsync(stream);
        return bmp;
    }

    private async void ShowPage(int index)
    {
        if (index < 0 || index >= PageViews.Count) return;
        _current = index;
        var generation = _generation;
        Raise(nameof(PageLabel));
        Raise(nameof(HasWords));
        UpdateFaderLinks();
        if (Thumbs.SelectedIndex != index) Thumbs.SelectedIndex = index;
        var view = PageViews[index];
        try
        {
            ImageSource src = view.ImagePath is not null
                ? await LoadImageFileAsync(view.ImagePath, 1600)
                : await RenderPdfPageAsync(_pdf!, view.PdfPage, 1600);
            if (generation != _generation || _current != index) return;
            PageImage.Source = src;
            FitPage();
            LayoutOverlay();
            LayoutDates();
        }
        catch (Exception ex)
        {
            EventLog.Write("error", new { where = "showPage", ex.Message });
        }
    }

    private void FitPage()
    {
        var w = Math.Max(100, PageScroller.ActualWidth - 16);
        PageHost.Width = w;
        if (PageImage.Source is BitmapImage b && b.PixelWidth > 0) PageHost.Height = w * b.PixelHeight / b.PixelWidth;
    }

    private void PageHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        LayoutOverlay();
        LayoutDates();
    }

    /// <summary>Blue frames on found dates: the chosen one bold with ✕, the others thin and clickable.</summary>
    private void LayoutDates()
    {
        DateCanvas.Children.Clear();
        var doc = _doc;
        if (doc?.Dates is not { Count: > 0 } dates || doc.Status != DocStatus.Done || _current < 0) return;
        double w = PageHost.ActualWidth, h = PageHost.ActualHeight;
        if (w <= 0 || h <= 0) return;
        var blue = new SolidColorBrush(ColorHelper.FromArgb(255, 30, 120, 220));
        foreach (var d in dates.Where(d => d.Page == _current))
        {
            var chosen = doc.ChosenDate is { } c && c.Page == d.Page && Math.Abs(c.X - d.X) < 1e-6 && Math.Abs(c.Y - d.Y) < 1e-6;
            const double pad = 4;
            var frame = new Border
            {
                Width = d.W * w + 2 * pad,
                Height = d.H * h + 2 * pad,
                BorderBrush = blue,
                BorderThickness = new Thickness(chosen ? 2.5 : 1),
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(ColorHelper.FromArgb(chosen ? (byte)28 : (byte)10, 30, 120, 220)),
                Opacity = chosen ? 1 : 0.75,
            };
            ToolTipService.SetToolTip(frame, chosen ? $"Datum im Dateinamen: {d.Date:dd.MM.yyyy}" : $"Als Datum übernehmen: {d.Date:dd.MM.yyyy}");
            frame.PointerPressed += (_, e) => e.Handled = true; // no panning on a frame
            if (!chosen)
            {
                frame.Tapped += (_, e) => { e.Handled = true; ViewModel.ChooseDate(doc, d, interactive: true); FocusNameEnd(); };
                frame.PointerEntered += (_, _) => { frame.Opacity = 1; ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.Hand); };
                frame.PointerExited += (_, _) => { frame.Opacity = 0.75; ProtectedCursor = null; };
            }
            Canvas.SetLeft(frame, d.X * w - pad);
            Canvas.SetTop(frame, d.Y * h - pad);
            DateCanvas.Children.Add(frame);
            if (chosen)
            {
                var x = new Button
                {
                    Width = 20, Height = 20, Padding = new Thickness(0), CornerRadius = new CornerRadius(10),
                    Background = blue, Foreground = new SolidColorBrush(Colors.White), BorderThickness = new Thickness(0),
                    Content = new FontIcon { Glyph = "\uE711", FontSize = 9 },
                };
                ToolTipService.SetToolTip(x, "Nicht dieses Datum (Scandatum verwenden)");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(x, "Datum verwerfen");
                x.PointerPressed += (_, e) => e.Handled = true;
                x.Click += (_, _) => { ViewModel.ChooseDate(doc, null, interactive: true); FocusNameEnd(); };
                Canvas.SetLeft(x, d.X * w + d.W * w + pad - 10);
                Canvas.SetTop(x, d.Y * h - pad - 10);
                DateCanvas.Children.Add(x);
            }
        }
    }

    /// <summary>Recognized words on top of the scan: one font size per line, each word stretched to its width.</summary>
    private void LayoutOverlay()
    {
        OverlayCanvas.Children.Clear();
        if (_words is null || _current < 0 || _current >= _words.Count) return;
        double w = PageHost.ActualWidth, h = PageHost.ActualHeight;
        if (w <= 0 || h <= 0) return;
        var brush = (Brush)Application.Current.Resources["OverlayTextBrush"];
        foreach (var line in GroupLines(_words[_current]))
        {
            var heights = line.Select(x => x.H).OrderBy(x => x).ToList();
            var lineH = heights[heights.Count / 2] * h;
            var top = line.Min(x => x.Y) * h;
            foreach (var word in line)
            {
                var tb = new TextBlock { Text = word.Text, FontSize = Math.Max(4, lineH * 1.2), Foreground = brush, TextLineBounds = TextLineBounds.Tight };
                tb.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                var mw = tb.DesiredSize.Width;
                if (mw > 0) tb.RenderTransform = new ScaleTransform { ScaleX = word.W * w / mw, ScaleY = 1 };
                Canvas.SetLeft(tb, word.X * w);
                Canvas.SetTop(tb, top);
                OverlayCanvas.Children.Add(tb);
            }
        }
        ApplyFade();
    }

    private static IEnumerable<List<OcrWord>> GroupLines(List<OcrWord> words)
    {
        var lines = new List<List<OcrWord>>();
        foreach (var wd in words.OrderBy(x => x.Y + x.H / 2))
        {
            var cy = wd.Y + wd.H / 2;
            var line = lines.LastOrDefault();
            if (line is not null && Math.Abs(line.Average(x => x.Y + x.H / 2) - cy) < Math.Max(wd.H, line.Average(x => x.H)) * 0.5)
                line.Add(wd);
            else
                lines.Add([wd]);
        }
        return lines;
    }

    private void FadeSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        ApplyFade();
        UpdateFaderLinks();
    }

    private void ApplyFade()
    {
        var t = FadeSlider.Value / 100.0;
        PageImage.Opacity = 1 - t;
        OverlayCanvas.Opacity = t;
    }

    /// <summary>The active end of the fader ("Scan" or "Text") is highlighted.</summary>
    private void UpdateFaderLinks()
    {
        var accent = Res("AccentTextFillColorPrimaryBrush");
        var normal = Res("TextFillColorSecondaryBrush");
        ShowScanLink.Foreground = FadeSlider.Value <= 50 ? accent : normal;
        ShowTextLink.Foreground = FadeSlider.Value > 50 ? accent : normal;
    }

    private void ShowScan_Click(object sender, RoutedEventArgs e) => FadeSlider.Value = 0;

    private void ShowText_Click(object sender, RoutedEventArgs e) => FadeSlider.Value = 100;

    // ---- drag to pan ----

    private bool _panning;
    private Windows.Foundation.Point _panStart;
    private double _panH, _panV;

    private void PageHost_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(PageScroller);
        if (!pt.Properties.IsLeftButtonPressed || (PageScroller.ScrollableWidth <= 0 && PageScroller.ScrollableHeight <= 0)) return;
        _panning = true;
        _panStart = pt.Position;
        _panH = PageScroller.HorizontalOffset;
        _panV = PageScroller.VerticalOffset;
        PageHost.CapturePointer(e.Pointer);
        ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.Hand);
        e.Handled = true;
    }

    private void PageHost_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_panning) return;
        var p = e.GetCurrentPoint(PageScroller).Position;
        PageScroller.ChangeView(_panH - (p.X - _panStart.X), _panV - (p.Y - _panStart.Y), null, true);
        e.Handled = true;
    }

    private void PageHost_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_panning) return;
        _panning = false;
        PageHost.ReleasePointerCaptures();
        ProtectedCursor = null;
    }

    private void Thumbs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Thumbs.SelectedIndex >= 0 && Thumbs.SelectedIndex != _current) ShowPage(Thumbs.SelectedIndex);
    }

    private void PrevPage_Click(object sender, RoutedEventArgs e) => ShowPage(Math.Max(0, _current - 1));

    private void NextPage_Click(object sender, RoutedEventArgs e) => ShowPage(Math.Min(PageViews.Count - 1, _current + 1));

    // ---- splitter ----

    private bool _dragging;
    private double _dragStartX;
    private double _dragStartWidth;
    private double _lastVisibleWidth = 260;

    private void ApplyListWidth(double width)
    {
        if (width < 120) width = 0;
        width = Math.Min(width, 600);
        ListColumn.Width = new GridLength(width);
        ListCard.Visibility = width == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (width > 0) _lastVisibleWidth = width;
    }

    private void Splitter_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _dragging = true;
        _dragStartX = e.GetCurrentPoint(this).Position.X;
        _dragStartWidth = ListColumn.Width.Value;
        Splitter.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void Splitter_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        var dx = e.GetCurrentPoint(this).Position.X - _dragStartX;
        ApplyListWidth(Math.Max(0, _dragStartWidth + dx));
    }

    private void Splitter_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        Splitter.ReleasePointerCaptures();
        ViewModel.ListWidth = ListColumn.Width.Value;
        EventLog.Write("ui", new { setting = "listWidth", value = ListColumn.Width.Value });
    }

    private void Splitter_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        ApplyListWidth(ListColumn.Width.Value == 0 ? _lastVisibleWidth : 0);
        ViewModel.ListWidth = ListColumn.Width.Value;
        EventLog.Write("ui", new { setting = "listWidth", value = ListColumn.Width.Value });
    }

    private void Splitter_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.SizeWestEast);
        SplitterGrip.Opacity = 0.8;
    }

    private void Splitter_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) ProtectedCursor = null;
        SplitterGrip.Opacity = 0.35;
    }

    // ---- delete document (two-step) ----

    private DocumentItem? _deleteArmed;
    private int _deleteGeneration;

    private void DeleteDoc_Click(object sender, RoutedEventArgs e) => DeleteSelected();

    private void DocList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Delete || (e.Key == Windows.System.VirtualKey.Enter && _deleteArmed is not null))
        {
            DeleteSelected();
            e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.Escape) DisarmDelete();
    }

    private void DeleteSelected()
    {
        var doc = ViewModel.Selected;
        if (doc is null || doc.IsBusy) return;
        if (_deleteArmed == doc)
        {
            DisarmDelete();
            ViewModel.DeleteDocument(doc);
            return;
        }
        // first press arms: the button turns into a red "Löschen?"
        _deleteArmed = doc;
        DeleteDocButton.Content = new TextBlock { Text = "Löschen?", Foreground = Res("ProblemBrush") };
        var generation = ++_deleteGeneration;
        _ = Task.Delay(4000).ContinueWith(_ => DispatcherQueue.TryEnqueue(() => { if (generation == _deleteGeneration) DisarmDelete(); }));
    }

    private void DisarmDelete()
    {
        _deleteArmed = null;
        _deleteGeneration++;
        DeleteDocButton.Content = new FontIcon { FontSize = 14, Glyph = "\uE74D" };
    }

    // ---- page tools ----

    private int _pageDeleteArmed = -1;
    private int _pageDeleteGeneration;

    private bool CanEditPages => _doc is { Status: DocStatus.Done } && _pdf is not null && PageViews.Count > 0;

    private List<(int page, int rotate)> CurrentOrder() => PageViews.Select(v => ((int)v.PdfPage, 0)).ToList();

    private void RotateLeft_Click(object sender, RoutedEventArgs e) => RotateCurrent(-90);

    private void RotateRight_Click(object sender, RoutedEventArgs e) => RotateCurrent(90);

    private void RotateCurrent(int degrees)
    {
        if (!CanEditPages || _current < 0) return;
        var ops = CurrentOrder();
        ops[_current] = (ops[_current].page, degrees);
        _ = ViewModel.EditPagesAsync(_doc!, ops);
    }

    private void DeletePage_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEditPages || _current < 0) return;
        if (PageViews.Count == 1) return; // a document keeps at least one page; delete the document instead
        if (_pageDeleteArmed != _current)
        {
            _pageDeleteArmed = _current;
            DeletePageIcon.Foreground = Res("ProblemBrush");
            ToolTipService.SetToolTip(DeletePageButton, "Nochmal klicken: Seite löschen");
            var generation = ++_pageDeleteGeneration;
            _ = Task.Delay(4000).ContinueWith(_ => DispatcherQueue.TryEnqueue(() => { if (generation == _pageDeleteGeneration) DisarmPageDelete(); }));
            return;
        }
        var ops = CurrentOrder();
        ops.RemoveAt(_current);
        DisarmPageDelete();
        _ = ViewModel.EditPagesAsync(_doc!, ops);
    }

    private void DisarmPageDelete()
    {
        _pageDeleteArmed = -1;
        _pageDeleteGeneration++;
        DeletePageIcon.ClearValue(FontIcon.ForegroundProperty);
        ToolTipService.SetToolTip(DeletePageButton, "Seite löschen");
    }

    private void RedoText_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Selected is not { } doc || sender is not MenuFlyoutItem { Tag: string tag }) return;
        _ = ViewModel.RedoTextAsync(doc, tag.Length == 0 ? null : tag);
    }

    private void Thumbs_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        if (!CanEditPages) return;
        var ops = CurrentOrder();
        if (ops.Select(o => o.page).SequenceEqual(Enumerable.Range(0, ops.Count))) return; // unchanged
        _ = ViewModel.EditPagesAsync(_doc!, ops);
    }

    // ---- name, source, folder, book ----

    private void NameBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            ViewModel.ApplyNameCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.Escape && ViewModel.Selected is { } d)
        {
            d.NameDraft = d.DisplayName;
            e.Handled = true;
        }
    }

    // the document whose name is being typed (the selection may already have changed when focus leaves)
    private DocumentItem? _nameDoc;

    private void NameBox_GotFocus(object sender, RoutedEventArgs e) => _nameDoc = ViewModel.Selected;

    private void NameBox_LostFocus(object sender, RoutedEventArgs e)
    {
        var doc = _nameDoc ?? ViewModel.Selected;
        _nameDoc = null;
        if (doc is not null) ViewModel.ApplyNameCommand.Execute(doc);
    }

    /// <summary>Ctrl+S saves (applies) the typed file name.</summary>
    private void SaveName_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        ViewModel.ApplyNameCommand.Execute(null);
        args.Handled = true;
    }

    /// <summary>Put the cursor at the end of the name so the user can type right after the date.</summary>
    private void FocusNameEnd()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            NameBox.Focus(FocusState.Programmatic);
            NameBox.SelectionStart = NameBox.Text.Length;
            NameBox.SelectionLength = 0;
        });
    }

    private void AutoDuplex_Click(object sender, RoutedEventArgs e) => ToggleAuto(true);

    private void AutoSimplex_Click(object sender, RoutedEventArgs e) => ToggleAuto(false);

    private void ToggleAuto(bool duplex)
    {
        ViewModel.ToggleAuto(duplex);
        // the toggle flips itself on click; the view model decides
        AutoDuplexToggle.IsChecked = ViewModel.AutoDuplexOn;
        AutoSimplexToggle.IsChecked = ViewModel.AutoSimplexOn;
        UpdateAutoSpin();
    }

    // the latched ∞ pulses gently while auto mode waits for paper: obviously "on and watching"
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? _spin;

    private void UpdateAutoSpin()
    {
        _spin?.Stop();
        _spin = null;
        AutoDuplexIcon.Opacity = 1;
        AutoSimplexIcon.Opacity = 1;
        if (!ViewModel.WaitingForPaper) return;
        var icon = ViewModel.AutoDuplexOn ? AutoDuplexIcon : AutoSimplexIcon;
        var anim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = 1, To = 0.35, Duration = new Duration(TimeSpan.FromSeconds(1.2)),
            AutoReverse = true, RepeatBehavior = Microsoft.UI.Xaml.Media.Animation.RepeatBehavior.Forever,
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(anim, icon);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(anim, "Opacity");
        _spin = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        _spin.Children.Add(anim);
        _spin.Begin();
    }

    private void DiscardConfirm_Click(object sender, RoutedEventArgs e)
    {
        DiscardFlyout.Hide();
        ViewModel.DiscardBookCommand.Execute(null);
    }

    private async void PickFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null || folder.Path == ViewModel.OutputFolder) return;
        ViewModel.OutputFolder = folder.Path;
        ViewModel.ReloadDocuments();
    }

    // ---- x:Bind helpers ----

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    public static bool Not(bool v) => !v;

    public static bool NotNull(object? o) => o is not null;

    public static bool IsDoneDoc(DocumentItem? doc) => doc?.Status == DocStatus.Done;

    public static Visibility ShowIfNull(object? o) => o is null ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility ShowIfAny(int n) => n > 0 ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility ShowIfMany(int n) => n > 1 ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility Doubtful(DocumentItem? doc, bool doubtful) => doc is not null && doubtful ? Visibility.Visible : Visibility.Collapsed;

    public static string GlassLabel(bool bookActive, bool blankPrompt) => blankPrompt ? "Nochmal scannen" : bookActive ? "Weiterscannen" : "Vom Glas 1×";

    public static Visibility ShowBookTools(bool bookActive, bool blankPrompt, bool scanning) => bookActive && !blankPrompt && !scanning ? Visibility.Visible : Visibility.Collapsed;

    public static bool CanDelete(object? selected, bool busy) => selected is not null && !busy;

    public static string InfoLine(string info, string? similarTo) => similarTo is null ? info : $"{info} · ähnlich wie {similarTo}";

    public static double ZeroIf(bool v) => v ? 0 : 1;

    public static double OneOrZero(bool v) => v ? 1 : 0;

    public static Visibility ShowBook(bool bookActive, bool blankPrompt) => bookActive && !blankPrompt ? Visibility.Visible : Visibility.Collapsed;

    public static bool Is(int value, int expected) => value == expected;

    public static double DimUnless(bool v) => v ? 1 : 0.45;

    public static double OneIf(bool v) => v ? 1 : 0.35;

    public static double OneIfAny(int n) => n > 0 ? 1 : 0;

    public static Visibility Hidden(bool v) => v ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility ShowIfNotNull(object? o) => o is null ? Visibility.Collapsed : Visibility.Visible;

    public static string ScanLabel(bool bookActive, bool blankPrompt) => blankPrompt ? "Nochmal scannen" : bookActive ? "Weiterscannen" : "Scannen";

    public static string SavesIn(string folder) => $"Speichert in {folder}";

    public static string Version() => MainWindow.AppTitle;

    /// <summary>Opens the shipped overview of third-party components and licenses (local file, default text editor).</summary>
    private void Licenses_Click(Microsoft.UI.Xaml.Documents.Hyperlink sender, Microsoft.UI.Xaml.Documents.HyperlinkClickEventArgs args)
    {
        var file = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt");
        if (!File.Exists(file)) return;
        Core.EventLog.Write("ui.licenses", new { });
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true });
    }

    public static string DiscardQuestion(int pages) => pages == 1 ? "1 Seite verwerfen?" : $"{pages} Seiten verwerfen?";

    public static Brush StatusBrush(bool problem) => problem ? Res("ProblemBrush") : Res("TextFillColorSecondaryBrush");

    public static Brush DeviceStroke(bool problem) => problem ? Res("ProblemBrush") : Res("DeviceLineBrush");

    public static Brush LampBrush(bool problem) => problem ? Res("ProblemBrush") : Res("OkBrush");

    /// <summary>Only a problem gets a tooltip.</summary>
    public static string? ConnectionTip(bool net) => net ? null : "Drucker nicht erreichbar";

    public static double InkHeight(int percent) => Math.Max(2, 34 * percent / 100.0);

    public static string InkTip(string color, int percent) => $"{MainPageViewModel.ColorName(color)}: etwa {percent} %";

    public static Brush InkBrush(string color) => new SolidColorBrush(color switch
    {
        "C" => ColorHelper.FromArgb(255, 0, 170, 230),
        "M" => ColorHelper.FromArgb(255, 220, 0, 120),
        "Y" => ColorHelper.FromArgb(255, 245, 200, 0),
        _ => ((SolidColorBrush)Res("InkBlackBrush")).Color,
    });
}
