using System.ComponentModel;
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

public sealed partial class MainPage : Page
{
    public MainPageViewModel ViewModel { get; }

    private ControlServer? _control;
    private DocumentItem? _shown;
    private string? _shownPath;
    private int _renderGeneration;

    public MainPage()
    {
        ViewModel = new MainPageViewModel(a => DispatcherQueue.TryEnqueue(() => a()));
        InitializeComponent();
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.ShowRequested += () => App.BringToFront();
        ViewModel.QuitRequested += () => App.Quit();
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
        RenderSelected();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainPageViewModel.Selected))
        {
            if (_shown is not null) _shown.PropertyChanged -= OnShownChanged;
            _shown = ViewModel.Selected;
            if (_shown is not null) _shown.PropertyChanged += OnShownChanged;
            RenderSelected();
        }
    }

    private void OnShownChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DocumentItem.FilePath) or nameof(DocumentItem.Status)) RenderSelected();
    }

    private async void RenderSelected()
    {
        var doc = ViewModel.Selected;
        var path = doc?.Status == DocStatus.Done ? doc.FilePath : null;
        if (path == _shownPath && PreviewPanel.Children.Count > 0) return;
        _shownPath = path;
        var generation = ++_renderGeneration;
        PreviewPanel.Children.Clear();
        PreviewHint.Visibility = Visibility.Visible;
        PreviewHint.Text = doc is null ? "Hier erscheint das fertige PDF." : doc.Status == DocStatus.Done ? "Lade Vorschau …" : $"{doc.StatusText} {doc.Info}";
        if (path is null || !File.Exists(path)) return;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            var pdf = await PdfDocument.LoadFromFileAsync(file);
            for (uint i = 0; i < pdf.PageCount && i < 30; i++)
            {
                if (generation != _renderGeneration) return;
                using var page = pdf.GetPage(i);
                using var stream = new InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(stream, new PdfPageRenderOptions { DestinationWidth = 900 });
                var bmp = new BitmapImage();
                await bmp.SetSourceAsync(stream);
                if (generation != _renderGeneration) return;
                PreviewPanel.Children.Add(new Border
                {
                    BorderBrush = new SolidColorBrush(Colors.Gray),
                    BorderThickness = new Thickness(1),
                    Child = new Image { Source = bmp, MaxWidth = 900, Stretch = Stretch.Uniform },
                });
                PreviewHint.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            PreviewHint.Text = "Vorschau nicht möglich: " + ex.Message;
        }
    }

    private void NameBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            ViewModel.ApplyNameCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void FolderBox_LostFocus(object sender, RoutedEventArgs e) => ViewModel.OutputFolder = FolderBox.Text;

    // ---- x:Bind helpers ----

    public static Brush Dot(bool ok) => new SolidColorBrush(ok ? ColorHelper.FromArgb(255, 16, 160, 90) : ColorHelper.FromArgb(255, 200, 60, 50));

    public static Brush ProblemBrush(bool problem) => problem
        ? new SolidColorBrush(ColorHelper.FromArgb(255, 200, 60, 50))
        : (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];

    public static double InkHeight(int percent) => Math.Max(2, 34 * percent / 100.0);

    public static string InkTip(string color, int percent) => $"{color}: etwa {percent} % (LC3217 / LC3219XL)";

    public static Brush InkBrush(string color) => new SolidColorBrush(color switch
    {
        "C" => ColorHelper.FromArgb(255, 0, 170, 230),
        "M" => ColorHelper.FromArgb(255, 220, 0, 120),
        "Y" => ColorHelper.FromArgb(255, 245, 200, 0),
        _ => ColorHelper.FromArgb(255, 40, 40, 40),
    });

    public static string BookLabel(bool active) => active ? "Weiter" : "Seite vom Glas";

    public static string Pages(int n) => n == 1 ? "1 Seite" : $"{n} Seiten";

    public static string Version() => $"Scanpult {typeof(MainPage).Assembly.GetName().Version?.ToString(3)}";
}
