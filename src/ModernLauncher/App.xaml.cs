using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using ModernLauncher.Services;
using ModernLauncher.Windows;

namespace ModernLauncher;

public partial class App : System.Windows.Application
{
    private SingleInstanceCoordinator? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        // WPF formats dates as en-US unless told otherwise. Follow the Windows culture so the
        // DatePicker shows e.g. 2026/10/20 on Japanese systems and matches the CurrentCulture
        // parsing used when a reminder is saved. Must run before any element is created.
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag)));
        if (e.Args.Contains("--verify-package"))
        {
            var window = new MainWindow(); // Load packaged WPF resources without user data or hooks.
            Shutdown(0);
            return;
        }

        // Development only: run against a separate data folder so real data is never read or
        // migrated. Single-instance hand-off and URL registration are skipped so the installed
        // copy is not affected.
        if (Environment.GetEnvironmentVariable("MODERNLAUNCHER_DATA_DIR") is { Length: > 0 } dataDir)
        {
            base.OnStartup(e);
            new MainWindow(new StateStore(System.IO.Path.Combine(dataDir, "launcher.json")), false).Show();
            return;
        }

        var link = DeskLink.FindInArguments(e.Args);
        _instance = SingleInstanceCoordinator.TryAcquire("App", message =>
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (Current.MainWindow is MainWindow window) window.RestoreFromSecondaryLaunch(message);
                }));
        }, link);
        if (_instance is null)
        {
            Shutdown(0);
            return;
        }

        base.OnStartup(e);
        try
        {
            if (Environment.ProcessPath is { } executable) UrlProtocolRegistration.RefreshIfRegistered(executable);
        }
        catch (Exception) { /* Links are optional; never block startup on the registry. */ }
        try
        {
            if (Environment.ProcessPath is { } executable) StartupRegistration.RefreshIfEnabled(executable);
        }
        catch (Exception) { /* Never block startup on the registry. */ }
        // Started by Windows at sign-in: stay in the tray until called.
        var startHidden = link is null && e.Args.Contains(StartupRegistration.StartupArgument);
        var main = new MainWindow { StartHidden = startHidden };
        if (startHidden) { main.ShowActivated = false; main.Opacity = 0; }
        main.Show();
        if (link is not null) main.OpenFromLink(link);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _instance?.Dispose(); }
        finally { base.OnExit(e); }
    }
}
