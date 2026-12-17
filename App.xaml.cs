using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace NcsPlayer;

public partial class App : System.Windows.Application
{
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NCS", "Player", "startup.log");

    protected override void OnStartup(StartupEventArgs e)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log("Unhandled exception", args.ExceptionObject as Exception);
        base.OnStartup(e);
    }

    private void Application_Startup(object sender, StartupEventArgs e)
    {
        try
        {
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
        }
        catch (Exception error)
        {
            Log("Window startup failed", error);
            MessageBox.Show($"NCS Player could not start. Details were saved to:\n{LogPath}\n\n{error}",
                "NCS Player startup error", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(-1);
        }
    }

    private void Application_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log("Dispatcher exception", e.Exception);
        MessageBox.Show($"NCS Player encountered an error. Details were saved to:\n{LogPath}\n\n{e.Exception}",
            "NCS Player error", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = false;
    }

    private void Application_Exit(object sender, ExitEventArgs e) => Log($"Application exited with code {e.ApplicationExitCode}");

    private static void Log(string message, Exception? error = null)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"[{DateTimeOffset.Now:O}] {message}{Environment.NewLine}{error}{Environment.NewLine}");
        }
        catch { }
    }
}
