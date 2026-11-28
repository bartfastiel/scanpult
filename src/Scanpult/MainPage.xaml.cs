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
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.ShowRequested += App.BringToFront;
        ViewModel.QuitRequested += App.Quit;
        ViewModel.AskBlankGlassPage = AskBlankGlassPageAsync;
        PageViews.CollectionChanged += (_, _) => { Raise(nameof(PageCount)); Raise(nameof(PageLabel)); };
        PageScroller.SizeChanged += (_, _) => FitPage();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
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
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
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
        _doc = doc;
        if (_doc is not null)
        {
            _doc.PropertyChanged += OnDocChanged;
            _doc.Pages.CollectionChanged += OnDocPagesChanged;
            foreach (var p in _doc.Pages) p.PropertyChanged += OnPageItemChanged;
        }
        Reload();
    }

    private void OnDocChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DocumentItem.Status) or nameof(DocumentItem.FilePath)) Reload();
    }

    private void OnDocPagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is null || _doc is null || _doc.Status == DocStatus.Done) return;
        foreach (PageItem p in e.NewItems)
        {
            p.PropertyChanged += OnPageItemChanged;
            var view = new PageView { Index = PageViews.Count, ImagePath = p.ImagePath, Label = PageText(p) };
            PageViews.Add(view);
            _ = LoadThumbFromFileAsync(view, _generation);
            ShowPage(PageViews.Count - 1); // follow the scan
        }
    }

    private void OnPageItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not PageItem p || _doc?.Status == DocStatus.Done) return;
        var view = PageViews.FirstOrDefault(v => v.ImagePath == p.ImagePath);
        if (view is null) return;
        view.Label = PageText(p);
        view.Dim = p.State == PageState.Blank ? 0.35 : 1;
    }

    private static string PageText(PageItem p) => p.State switch
    {
        PageState.Blank => $"{p.Number} · leer",
        PageState.Recognized => $"{p.Number} · Text ✓",
        _ => $"{p.Number}",
    };

    private async void Reload()
    {
        var generation = ++_generation;
        PageViews.Clear();
        _words = null;
        _current = -1;
        PageImage.Source = null;
        OverlayCanvas.Children.Clear();
        Raise(nameof(HasWords));
        Raise(nameof(PageLabel));
        var doc = _doc;
        if (doc is null) return;

        if (doc.Status == DocStatus.Done && doc.FilePath is { } path && File.Exists(path))
        {
            try
            {
                if (_pdfPath != path)
                {
                    var file = await StorageFile.GetFileFromPathAsync(path);
                    _pdf = await PdfDocument.LoadFromFileAsync(file);
                    _pdfPath = path;
                }
                if (generation != _generation || _pdf is null) return;
                for (uint i = 0; i < _pdf.PageCount; i++)
                    PageViews.Add(new PageView { Index = (int)i, PdfPage = i, Label = $"{i + 1}" });
                ShowPage(0);
                foreach (var v in PageViews.ToList())
                {
                    if (generation != _generation) return;
                    v.Thumb = await RenderPdfPageAsync(_pdf, v.PdfPage, 160);
                }
                var words = await Task.Run(() => OcrSession.ReadWordsAsync(ViewModel.Settings, path, CancellationToken.None));
                if (generation != _generation) return;
                _words = words;
                Raise(nameof(HasWords));
                LayoutOverlay();
            }
            catch (Exception ex)
            {
                EventLog.Write("error", new { where = "preview", ex.Message });
            }
        }
        else
        {
            foreach (var p in doc.Pages)
            {
                var view = new PageView { Index = PageViews.Count, ImagePath = p.ImagePath, Label = PageText(p), Dim = p.State == PageState.Blank ? 0.35 : 1 };
                PageViews.Add(view);
                _ = LoadThumbFromFileAsync(view, generation);
            }
            if (PageViews.Count > 0) ShowPage(PageViews.Count - 1);
        }
    }

    private async Task LoadThumbFromFileAsync(PageView view, int generation)
    {
        try
        {
            var bmp = await LoadImageFileAsync(view.ImagePath!, 160);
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
        }
        catch (Exception ex)
        {
            EventLog.Write("error", new { where = "showPage", ex.Message });
        }
    }

    private void FitPage()
    {
        var w = Math.Max(100, PageScroller.ActualWidth - 8);
        PageHost.Width = w;
        if (PageImage.Source is BitmapImage b && b.PixelWidth > 0) PageHost.Height = w * b.PixelHeight / b.PixelWidth;
    }

    private void PageHost_SizeChanged(object sender, SizeChangedEventArgs e) => LayoutOverlay();

    private void LayoutOverlay()
    {
        OverlayCanvas.Children.Clear();
        if (_words is null || _current < 0 || _current >= _words.Count) return;
        double w = PageHost.ActualWidth, h = PageHost.ActualHeight;
        if (w <= 0 || h <= 0) return;
        var brush = (Brush)Application.Current.Resources["OverlayTextBrush"];
        foreach (var word in _words[_current])
        {
            var tb = new TextBlock
            {
                Text = word.Text,
                FontSize = Math.Max(4, word.H * h * 0.95),
                Foreground = brush,
                LineHeight = word.H * h,
            };
            Canvas.SetLeft(tb, word.X * w);
            Canvas.SetTop(tb, word.Y * h - word.H * h * 0.18);
            OverlayCanvas.Children.Add(tb);
        }
        ApplyFade();
    }

    private void FadeSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e) => ApplyFade();

    private void ApplyFade()
    {
        var t = FadeSlider.Value / 100.0;
        PageImage.Opacity = 1 - t;
        OverlayCanvas.Opacity = t;
    }

    private void ShowScan_Click(object sender, RoutedEventArgs e) => FadeSlider.Value = 0;

    private void ShowText_Click(object sender, RoutedEventArgs e) => FadeSlider.Value = 100;

    private void Thumbs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Thumbs.SelectedIndex >= 0 && Thumbs.SelectedIndex != _current) ShowPage(Thumbs.SelectedIndex);
    }

    private void PrevPage_Click(object sender, RoutedEventArgs e) => ShowPage(Math.Max(0, _current - 1));

    private void NextPage_Click(object sender, RoutedEventArgs e) => ShowPage(Math.Min(PageViews.Count - 1, _current + 1));

    private async Task<string> AskBlankGlassPageAsync(int number)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Seite {number} ist leer",
            Content = "Liegt die Vorlage mit der Schrift nach unten auf dem Glas?",
            PrimaryButtonText = "Nochmal scannen",
            SecondaryButtonText = "Trotzdem behalten",
            CloseButtonText = "Weglassen",
            DefaultButton = ContentDialogButton.Primary,
        };
        var result = await dialog.ShowAsync();
        return result switch
        {
            ContentDialogResult.Primary => "rescan",
            ContentDialogResult.Secondary => "keep",
            _ => "drop",
        };
    }

    // ---- name, sides, folder ----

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

    private void NameBox_LostFocus(object sender, RoutedEventArgs e) => ViewModel.ApplyNameCommand.Execute(null);

    private void Source_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag }) ViewModel.SourceIndex = int.Parse(tag);
        DuplexToggle.IsChecked = ViewModel.SourceIndex == 0;
        SimplexToggle.IsChecked = ViewModel.SourceIndex == 1;
        GlassToggle.IsChecked = ViewModel.SourceIndex == 2;
    }

    private void FolderBox_LostFocus(object sender, RoutedEventArgs e) => SetFolder(FolderBox.Text);

    private void FolderBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter) SetFolder(FolderBox.Text);
    }

    private async void PickFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
        {
            FolderBox.Text = folder.Path;
            SetFolder(folder.Path);
        }
    }

    private void SetFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path == ViewModel.OutputFolder) return;
        ViewModel.OutputFolder = path;
        ViewModel.ReloadDocuments();
    }

    // ---- x:Bind helpers ----

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    public static bool Not(bool v) => !v;

    public static bool Is(int value, int expected) => value == expected;

    public static double DimIf(bool v) => v ? 0.5 : 1;

    public static string ScanLabel(bool bookActive) => bookActive ? "Nächste Seite" : "Scannen";

    public static string FinishLabel(int pages) => pages == 1 ? "Fertig · 1 Seite" : $"Fertig · {pages} Seiten";

    public static Visibility ShowFinish(bool bookActive, bool scanning) => bookActive && !scanning ? Visibility.Visible : Visibility.Collapsed;

    public static bool NotNull(object? o) => o is not null;

    public static Visibility Hidden(bool v) => v ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility ShowIfMany(int n) => n > 1 ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility ShowIfAny(int n) => n > 0 ? Visibility.Visible : Visibility.Collapsed;

    public static InfoBarSeverity Severity(bool error) => error ? InfoBarSeverity.Error : InfoBarSeverity.Informational;

    public static Brush SummaryBrush(bool problem) => problem ? Res("ProblemBrush") : Res("TextFillColorPrimaryBrush");

    public static Brush DeviceStroke(bool problem) => problem ? Res("ProblemBrush") : Res("DeviceLineBrush");

    public static Brush LampBrush(bool problem) => problem ? Res("ProblemBrush") : Res("OkBrush");

    public static string ConnectionTip(bool usb, bool net, string host) =>
        $"USB: {(usb ? "verbunden" : "nicht verbunden")}\nNetz: {(net ? $"verbunden ({host})" : "nicht erreichbar")}";

    public static double InkHeight(int percent) => Math.Max(2, 42 * percent / 100.0);

    public static string InkTip(string color, int percent) => color switch
    {
        "BK" => "Schwarz",
        "C" => "Cyan",
        "M" => "Magenta",
        "Y" => "Gelb",
        _ => color,
    } + $": etwa {percent} %";

    public static Brush InkBrush(string color) => new SolidColorBrush(color switch
    {
        "C" => ColorHelper.FromArgb(255, 0, 170, 230),
        "M" => ColorHelper.FromArgb(255, 220, 0, 120),
        "Y" => ColorHelper.FromArgb(255, 245, 200, 0),
        _ => ColorHelper.FromArgb(255, 30, 30, 30),
    });

    public static string AboutText(string host) =>
        $"Brother MFC-J5730DW · {host}\nScanpult {typeof(MainPage).Assembly.GetName().Version?.ToString(3)} · Texterkennung auf diesem PC";
}
