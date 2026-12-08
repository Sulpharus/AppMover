using System.IO;
using System.Windows;
using System.Windows.Threading;
using AppMover.Helpers;

namespace AppMover;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Explicit until the main window is up: a message box or the intro closing must not end the app early.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // Catch unhandled exceptions on the UI thread
        DispatcherUnhandledException += (_, ex) =>
        {
            LogCrash(ex.Exception);
            ex.Handled = true;
            MessageBox.Show(ex.Exception.ToString(), "Unhandled Error", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        };

        // Catch unhandled exceptions on background threads
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
        {
            if (ex.ExceptionObject is Exception err) LogCrash(err);
        };

        // Debug aid: --splash-frames <dir> renders the intro every 0.1 s to PNGs and exits (no admin rights needed).
        int fi = Array.FindIndex(e.Args, a => a.Equals("--splash-frames", StringComparison.OrdinalIgnoreCase));
        if (fi >= 0 && fi + 1 < e.Args.Length)
        {
            Branding.SplashWindow.FramesDir = e.Args[fi + 1];
            new Branding.SplashWindow(new Branding.AppMoverLogo()).Show();
            return;
        }

        // Require administrator — manifest also requests it, this is a belt-and-suspenders check.
        if (!PrivilegeHelper.IsElevated())
        {
            MessageBox.Show(
                "AppMover must run as Administrator.\n\nPlease right-click the executable and choose \"Run as administrator\".",
                "Elevation Required", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(1);
            return;
        }

        // Intro animation, then the main window (--nosplash skips it). The splash must not count as the main window.
        Branding.SplashWindow.Run(new Branding.AppMoverLogo(), () =>
        {
            var main = new MainWindow();
            MainWindow = main;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            main.Show();
            main.Activate();
        }, skip: e.Args.Contains("--nosplash", StringComparer.OrdinalIgnoreCase));
    }

    private static void LogCrash(Exception ex)
    {
        try
        {
            var log = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AppMover", "crash.log");
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            File.WriteAllText(log, $"{DateTime.Now:u}\n{ex}");
        }
        catch { }
    }
}
