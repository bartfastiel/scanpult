using Microsoft.UI.Xaml;

namespace Scanpult;

/// <summary>Hosts MainPage; the page provides its own title bar (toolbar) and registers it with the window.</summary>
public sealed partial class MainWindow : Window
{
    public static string AppTitle => $"Scanpult {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        Title = AppTitle;
        RootFrame.Navigate(typeof(MainPage));
    }
}
