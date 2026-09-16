using System.Text;

namespace CallPeek.Tray;

/// <summary>
/// Small rolling log. Useful while rolling CallPeek out across the office —
/// "it stopped showing calls" is usually a registration problem, visible here.
/// </summary>
public static class Logging
{
    private static readonly Lock Sync = new();
    private static string? _file;
    private static bool _enabled;

    public static string LogDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CallPeek", "logs");

    public static void Init(bool enabled)
    {
        _enabled = enabled;
        if (!enabled) return;

        try
        {
            Directory.CreateDirectory(LogDirectory);
            _file = Path.Combine(LogDirectory, $"callpeek-{DateTime.Now:yyyyMMdd}.log");
            Roll();
        }
        catch
        {
            // Logging must never take the app down.
            _enabled = false;
        }
    }

    /// <summary>Keeps the last 7 daily logs.</summary>
    private static void Roll()
    {
        try
        {
            var files = new DirectoryInfo(LogDirectory)
                .GetFiles("callpeek-*.log")
                .OrderByDescending(f => f.Name)
                .Skip(7);
            foreach (var f in files) f.Delete();
        }
        catch
        {
            // Non-fatal.
        }
    }

    public static void Write(string line)
    {
        if (!_enabled || _file is null) return;
        lock (Sync)
        {
            try
            {
                File.AppendAllText(_file, $"{DateTime.Now:HH:mm:ss} {line}{Environment.NewLine}", Encoding.UTF8);
            }
            catch
            {
                // Disk full, file locked, roaming profile weirdness — never propagate.
            }
        }
    }
}
