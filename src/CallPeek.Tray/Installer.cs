using System.Diagnostics;
using CallPeek.Core;
using Microsoft.Win32;

namespace CallPeek.Tray;

/// <summary>
/// CallPeek.exe is its own installer. Everything is per user (HKCU and %LOCALAPPDATA%),
/// so no step ever asks for administrator rights.
/// </summary>
internal static class Installer
{
    public const string BackgroundArg = "--background";
    public const string UninstallArg = "--uninstall";
    public const string QuietArg = "--quiet";

    private const string ExeName = "CallPeek.exe";
    private const string ConfigName = "callpeek.json";
    private const string ValueName = "CallPeek";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\CallPeek";

    private static string LocalAppData =>
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    private static string InstallDir => Path.Combine(LocalAppData, "Programs", "CallPeek");
    public static string InstalledExe => Path.Combine(InstallDir, ExeName);

    private static string DataDir => Path.Combine(LocalAppData, "CallPeek");
    public static string ConfigPath => Path.Combine(DataDir, ConfigName);

    private static string StartMenuLink =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "CallPeek.lnk");

    public static bool IsInstalled => File.Exists(InstalledExe);

    public static bool IsRunningInstalled =>
        string.Equals(Environment.ProcessPath, InstalledExe, StringComparison.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- install

    /// <summary>Settings to pre-fill: the current ones, or those of a hand-copied 1.0.</summary>
    public static WatcherConfig FindExistingConfig(IEnumerable<string> oldFolders)
    {
        foreach (var path in oldFolders.Select(f => Path.Combine(f, ConfigName)).Prepend(ConfigPath))
        {
            if (!File.Exists(path)) continue;
            try { return WatcherConfig.Read(path); }
            catch { /* Unreadable: try the next one. */ }
        }
        return new WatcherConfig();
    }

    /// <summary>Returns the leftovers of old versions that could not be deleted.</summary>
    public static async Task<List<string>> InstallAsync(
        WatcherConfig cfg, bool startWithWindows, IReadOnlyList<string> oldFoldersToRemove)
    {
        await Task.Run(() =>
        {
            StopOtherInstances();
            CopyExe();
        });

        cfg.Save(ConfigPath);
        ShellLink.Create(StartMenuLink, InstalledExe, "Shows who is calling");
        RemoveOldStartupLinks();
        SetStartWithWindows(startWithWindows);
        RegisterUninstaller();

        // Last, so the old copy and its settings survive if anything above fails.
        return await Task.Run(() => oldFoldersToRemove.SelectMany(RemoveOldFolder).ToList());
    }

    // ---------------------------------------------------------------- versions before 1.1

    /// <summary>
    /// Version 1.0 was copied by hand, so it can be in any folder. It is found through a running
    /// copy, a Startup shortcut, or the firewall rule Windows made when it first ran.
    /// </summary>
    public static List<string> FindOldFolders()
    {
        var exes = new List<string?>();
        foreach (var process in OtherInstances())
        {
            using (process) exes.Add(TryGetPath(process));
        }
        exes.AddRange(OldStartupLinks().Select(l => l.Target));
        exes.AddRange(FirewallRulePaths());

        var folders = exes.Where(IsOldExe).Select(e => Path.GetDirectoryName(e)!).ToList();

        // The new exe may have been saved over the old one, leaving just the settings file.
        var here = Path.GetDirectoryName(Environment.ProcessPath)!;
        if (File.Exists(Path.Combine(here, ConfigName))) folders.Add(here);

        return folders.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool IsOldExe(string? path)
    {
        try
        {
            if (path is null || !File.Exists(path)) return false;
            var info = FileVersionInfo.GetVersionInfo(path);
            return info.ProductName == "CallPeek" && (info.FileMajorPart, info.FileMinorPart) is (1, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static List<string> FirewallRulePaths()
    {
        var paths = new List<string>();
        try
        {
            using var rules = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules");
            foreach (var name in rules?.GetValueNames() ?? [])
            {
                // "v2.33|Action=Allow|Dir=In|...|App=C:\folder\callpeek.exe|..."
                var app = (rules!.GetValue(name) as string)?.Split('|')
                    .FirstOrDefault(f => f.StartsWith("App=", StringComparison.OrdinalIgnoreCase));
                if (app is not null && app.EndsWith('\\' + ExeName, StringComparison.OrdinalIgnoreCase))
                    paths.Add(Environment.ExpandEnvironmentVariables(app[4..]));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Only one of several ways to find an old copy.
        }
        return paths;
    }

    /// <summary>
    /// Deletes only the files CallPeek 1.0 consisted of, and the folder only if it was
    /// CallPeek's own and is now empty: the exe may have been sitting on someone's desktop.
    /// </summary>
    private static List<string> RemoveOldFolder(string folder)
    {
        var failed = new List<string>();
        var files = new List<string> { ConfigName, "callpeek.example.json" };
        if (IsOldExe(Path.Combine(folder, ExeName))) files.Insert(0, ExeName);

        foreach (var path in files.Select(f => Path.Combine(folder, f)))
        {
            // The old exe can stay locked for a moment after its process ends.
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt == 8)
                    {
                        failed.Add(path);
                        break;
                    }
                    Thread.Sleep(250);
                }
            }
        }

        try
        {
            if (Path.GetFileName(folder).Contains("callpeek", StringComparison.OrdinalIgnoreCase) &&
                !Directory.EnumerateFileSystemEntries(folder).Any())
                Directory.Delete(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failed.Add(folder);
        }
        return failed;
    }

    private static void CopyExe()
    {
        Directory.CreateDirectory(InstallDir);
        var temp = InstalledExe + ".new";

        // A stream copy leaves behind the "downloaded from the internet" mark, so Windows
        // does not warn a second time about the installed copy.
        using (var source = File.OpenRead(Environment.ProcessPath!))
        using (var target = File.Create(temp))
            source.CopyTo(target);

        // The old exe can stay locked for a moment after its process ends.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temp, InstalledExe, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < 20 && (ex is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(250);
            }
        }
    }

    private static void RegisterUninstaller()
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", "CallPeek");
        key.SetValue("DisplayVersion", Application.ProductVersion.Split('+')[0]);
        key.SetValue("Publisher", "pwcom");
        key.SetValue("DisplayIcon", InstalledExe);
        key.SetValue("InstallLocation", InstallDir);
        key.SetValue("UninstallString", $"\"{InstalledExe}\" {UninstallArg}");
        key.SetValue("QuietUninstallString", $"\"{InstalledExe}\" {UninstallArg} {QuietArg}");
        key.SetValue("EstimatedSize", (int)(new FileInfo(InstalledExe).Length / 1024), RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    // ---------------------------------------------------------------- start with Windows

    public static bool StartsWithWindows()
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        if (run?.GetValue(ValueName) is null) return false;

        // Task Manager's "Disable" leaves the Run value and records an odd first byte here.
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
        return approved?.GetValue(ValueName) is not byte[] { Length: > 0 } state || (state[0] & 1) == 0;
    }

    public static void SetStartWithWindows(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) run.SetValue(ValueName, $"\"{InstalledExe}\" {BackgroundArg}");
        else run.DeleteValue(ValueName, throwOnMissingValue: false);

        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
        approved?.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    /// <summary>Startup-folder shortcuts made by hand for 1.0; left alone they would start a second copy.</summary>
    private static IEnumerable<(string Link, string Target)> OldStartupLinks()
    {
        var dir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        if (!Directory.Exists(dir)) yield break;

        foreach (var link in Directory.GetFiles(dir, "*.lnk"))
        {
            var target = ShellLink.ReadTarget(link);
            if (target is not null &&
                string.Equals(Path.GetFileName(target), ExeName, StringComparison.OrdinalIgnoreCase))
                yield return (link, target);
        }
    }

    private static void RemoveOldStartupLinks()
    {
        foreach (var (link, _) in OldStartupLinks()) File.Delete(link);
    }

    // ---------------------------------------------------------------- running copies

    private static List<Process> OtherInstances()
    {
        using var self = Process.GetCurrentProcess();
        var found = new List<Process>();
        foreach (var p in Process.GetProcessesByName("CallPeek"))
        {
            if (p.Id != self.Id && p.SessionId == self.SessionId) found.Add(p);
            else p.Dispose();
        }
        return found;
    }

    private static string? TryGetPath(Process p)
    {
        try { return p.MainModule?.FileName; }
        catch { return null; }
    }

    private static void StopOtherInstances()
    {
        var others = OtherInstances();
        if (others.Count == 0) return;

        // Ask first, so it can de-register from the PBX. Version 1.0 does not listen for
        // this and has to be ended.
        bool asked = InstanceSignals.Send(InstanceSignals.Quit);
        foreach (var p in others)
        {
            using (p)
            {
                if (asked && p.WaitForExit(6000)) continue;
                try
                {
                    p.Kill();
                    p.WaitForExit(3000);
                }
                catch (InvalidOperationException)
                {
                    // Already gone.
                }
            }
        }
    }

    // ---------------------------------------------------------------- uninstall

    public static int Uninstall(bool quiet)
    {
        bool deleteData = false;
        if (!quiet)
        {
            var remove = new TaskDialogButton("Uninstall");
            var page = new TaskDialogPage
            {
                Caption = "CallPeek",
                Heading = "Uninstall CallPeek?",
                Text = "This PC will stop showing who is calling. The phones are not affected.",
                Verification = new TaskDialogVerificationCheckBox("Also delete my settings and logs"),
                Buttons = { remove, TaskDialogButton.Cancel },
                DefaultButton = remove,
            };
            if (TaskDialog.ShowDialog(page) != remove) return 1;
            deleteData = page.Verification.Checked;
        }

        StopOtherInstances();
        SetStartWithWindows(false);
        File.Delete(StartMenuLink);
        if (deleteData && Directory.Exists(DataDir)) Directory.Delete(DataDir, recursive: true);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);

        if (!quiet)
            MessageBox.Show("CallPeek has been uninstalled.", "CallPeek",
                MessageBoxButtons.OK, MessageBoxIcon.Information);

        // A running exe cannot delete itself, so a hidden command does it once we have exited.
        // rmdir without /s only removes the folder if nothing else is in it.
        if (IsInstalled)
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                Arguments = $"/d /c \"(for /l %i in (1,1,15) do @if exist \"{InstalledExe}\" " +
                            $"(ping -n 2 127.0.0.1 >nul & del /f /q \"{InstalledExe}\")) & rmdir \"{InstallDir}\"\"",
                WorkingDirectory = Path.GetTempPath(),
                CreateNoWindow = true,
                UseShellExecute = false,
            });
        }
        return 0;
    }
}
