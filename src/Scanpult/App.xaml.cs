using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Scanpult.Core;

namespace Scanpult;

public partial class App : Application
{
    public static Window Window { get; private set; } = null!;

    public static Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; private set; } = null!;

    public static nint WindowHandle => WinRT.Interop.WindowNative.GetWindowHandle(Window);

    /// <summary>Disposed on quit (control server, view model).</summary>
    public static List<IDisposable> Disposables { get; } = [];

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            EventLog.Write("error", new { where = "ui", type = e.Exception.GetType().Name, e.Exception.Message, e.Exception.StackTrace });
            e.Handled = true; // keep the app alive; the error is in the log and in the activity line
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            EventLog.Write("error", new { where = "domain", message = (e.ExceptionObject as Exception)?.ToString() });
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            EventLog.Write("error", new { where = "task", e.Exception.Message });
            e.SetObserved();
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        EventLog.Write("app.start", new
        {
            version = typeof(App).Assembly.GetName().Version?.ToString(3),
            pid = Environment.ProcessId,
            exe = Environment.ProcessPath,
        });
        DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        Window = new MainWindow();
        Window.Closed += (_, _) => Shutdown();
        Window.AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 880));
        if (Window.AppWindow.Presenter is OverlappedPresenter op)
        {
            op.PreferredMinimumWidth = 1000; // the toolbar needs this much
            op.PreferredMinimumHeight = 560;
        }
        Window.Activate();
    }

    public static void BringToFront()
    {
        if (Window.AppWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Minimized) p.Restore();
        Window.AppWindow.Show();
        Window.Activate();
    }

    private static bool s_shutdown;

    private static void Shutdown()
    {
        if (s_shutdown) return;
        s_shutdown = true;
        EventLog.Write("app.stop", new { pid = Environment.ProcessId });
        foreach (var d in Disposables)
        {
            try { d.Dispose(); } catch { }
        }
    }

    public static void Quit()
    {
        Shutdown();
        Current.Exit();
    }
}
