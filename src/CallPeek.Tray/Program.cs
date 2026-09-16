using System.Windows.Forms;
using CallPeek.Core;

namespace CallPeek.Tray;

internal static class Program
{
    private const string ConfigName = "callpeek.json";

    [STAThread]
    private static int Main(string[] args)
    {
        // One instance per user: two copies would fight over the same UDP port.
        using var mutex = new Mutex(true, @"Local\CallPeek.SingleInstance", out bool isFirst);
        if (!isFirst)
        {
            MessageBox.Show(
                "CallPeek is already running.\n\nLook for the handset icon in the notification area.",
                "CallPeek", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }

        ApplicationConfiguration.Initialize();

        string configPath = args.Length > 0
            ? args[0]
            : Path.Combine(AppContext.BaseDirectory, ConfigName);

        WatcherConfig cfg;
        try
        {
            cfg = WatcherConfig.Load(configPath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"""
                CallPeek could not read its configuration.

                {ex.Message}

                Expected file:
                {configPath}
                """,
                "CallPeek", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        Logging.Init(cfg.LogToFile);
        Logging.Write($"--- CallPeek starting, extension {cfg.Extension} -> {cfg.Server}:{cfg.ServerPort} ---");

        // A crash in a background task must not vanish silently into the tray.
        Application.ThreadException += (_, e) =>
        {
            Logging.Write($"UI exception: {e.Exception}");
            MessageBox.Show($"CallPeek hit an error:\n\n{e.Exception.Message}",
                "CallPeek", MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Logging.Write($"Fatal: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Logging.Write($"Background task error: {e.Exception}");
            e.SetObserved();
        };

        using var app = new TrayApp(cfg, Logging.Write);
        Application.Run(app);

        Logging.Write("--- CallPeek stopped ---");
        return 0;
    }
}
