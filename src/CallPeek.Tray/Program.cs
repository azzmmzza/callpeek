using System.Diagnostics;
using System.Windows.Forms;
using CallPeek.Core;

namespace CallPeek.Tray;

/// <summary>
/// One exe, three roles:
///   run from anywhere else    -> setup window that installs or updates CallPeek
///   run from its install dir  -> the tray app
///   --uninstall               -> removes everything again
/// Passing a config file path runs the tray app with that file, without installing.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        // A crash in a background task must not vanish silently into the tray.
        Application.ThreadException += (_, e) =>
        {
            Logging.Write($"UI exception: {e.Exception}");
            ShowError($"CallPeek hit an error:\n\n{e.Exception.Message}");
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Logging.Write($"Fatal: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Logging.Write($"Background task error: {e.Exception}");
            e.SetObserved();
        };

        try
        {
            if (args.Contains(Installer.UninstallArg))
                return Installer.Uninstall(args.Contains(Installer.QuietArg));

            var portableConfig = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
            if (portableConfig is null && !Installer.IsRunningInstalled) return RunSetup();

            return RunTray(portableConfig, background: args.Contains(Installer.BackgroundArg));
        }
        catch (Exception ex)
        {
            Logging.Write($"Fatal: {ex}");
            ShowError($"CallPeek hit an error:\n\n{ex.Message}");
            return 1;
        }
    }

    private static int RunSetup()
    {
        using var mutex = new Mutex(true, @"Local\CallPeek.Setup", out bool isFirst);
        if (!isFirst) return 0;

        bool update = Installer.IsInstalled;
        var oldFolders = Installer.FindOldFolders();
        SettingsForm? form = null;
        form = new SettingsForm(
            update ? "Update CallPeek" : "Set up CallPeek",
            "CallPeek shows who is calling on the office phones. It cannot answer or make calls.",
            update ? "Update" : "Install",
            Installer.FindExistingConfig(oldFolders),
            startWithWindows: !update || Installer.StartsWithWindows(),
            async (cfg, autostart) =>
            {
                form!.SetStatus(update ? "Updating…" : "Installing…", StatusColours.Neutral);
                var leftovers = await Installer.InstallAsync(
                    cfg, autostart, form.RemoveOldVersion ? oldFolders : []);
                if (leftovers.Count > 0)
                    MessageBox.Show(form,
                        "CallPeek is installed, but these parts of the old version could not be deleted:\n\n" +
                        string.Join("\n", leftovers),
                        "CallPeek", MessageBoxButtons.OK, MessageBoxIcon.Warning);

                // The installed copy opens its own window, which shows whether it connected.
                Process.Start(new ProcessStartInfo(Installer.InstalledExe) { UseShellExecute = false })?.Dispose();
                form.Dispose();
                Application.ExitThread();
            },
            oldFolders);

        Application.Run(form);
        return 0;
    }

    private static int RunTray(string? portableConfig, bool background)
    {
        // One instance per user: two copies would fight over the same UDP port.
        using var mutex = new Mutex(true, @"Local\CallPeek.SingleInstance", out bool isFirst);
        if (!isFirst)
        {
            if (!background) InstanceSignals.Send(InstanceSignals.ShowSettings);
            return 0;
        }

        var configPath = portableConfig ?? Installer.ConfigPath;
        WatcherConfig cfg;
        string? problem = null;
        try
        {
            cfg = File.Exists(configPath) ? WatcherConfig.Read(configPath) : new WatcherConfig();
        }
        catch (Exception ex)
        {
            cfg = new WatcherConfig();
            problem = $"The settings file could not be read, so please enter them again. ({ex.Message})";
        }

        Logging.Init(cfg.LogToFile);
        Logging.Write($"--- CallPeek {Application.ProductVersion} starting, config {configPath} ---");

        using var app = new TrayApp(cfg, configPath, isPortable: portableConfig is not null, problem);
        if (!background) app.ShowSettings();
        Application.Run(app);

        Logging.Write("--- CallPeek stopped ---");
        return 0;
    }

    private static void ShowError(string text) =>
        MessageBox.Show(text, "CallPeek", MessageBoxButtons.OK, MessageBoxIcon.Error);
}
