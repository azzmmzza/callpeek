using System.Text.Json;
using System.Text.Json.Serialization;

namespace CallPeek.Core;

public sealed class WatcherConfig
{
    /// <summary>PBX host or IP. Asterisk lives at 192.168.2.79 on the office LAN.</summary>
    public string Server { get; set; } = "192.168.2.79";

    public int ServerPort { get; set; } = 5060;

    /// <summary>This PC's own extension. Must exist on the PBX and be in the ring group to receive calls.</summary>
    public string Extension { get; set; } = "";

    public string Password { get; set; } = "";

    /// <summary>Local UDP port to bind. 0 picks a free one, but a fixed port is friendlier to firewall rules.</summary>
    public int LocalPort { get; set; } = 5062;

    /// <summary>Registration lifetime requested from the PBX, in seconds.</summary>
    public int RegisterExpirySeconds { get; set; } = 300;

    /// <summary>How long the on-screen banner lingers after the call stops ringing.</summary>
    public int ClearDelaySeconds { get; set; } = 2;

    /// <summary>Show the always-on-top banner as well as the tray balloon.</summary>
    public bool ShowBanner { get; set; } = true;

    /// <summary>Write a rolling log next to the executable. Useful while rolling this out.</summary>
    public bool LogToFile { get; set; } = true;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static WatcherConfig Load(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException(
                $"Config file not found: {path}\n" +
                "Copy callpeek.example.json next to the executable as callpeek.json and fill in your extension.");

        var json = File.ReadAllText(path);
        var cfg = JsonSerializer.Deserialize<WatcherConfig>(json, Options)
                  ?? throw new InvalidDataException($"Could not parse {path}");
        cfg.Validate();
        return cfg;
    }

    public void Save(string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(this, Options));

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Server))
            throw new InvalidDataException("Config: 'server' must be set.");
        if (string.IsNullOrWhiteSpace(Extension))
            throw new InvalidDataException("Config: 'extension' must be set (e.g. \"22\").");
        if (string.IsNullOrWhiteSpace(Password))
            throw new InvalidDataException("Config: 'password' must be set.");
        if (RegisterExpirySeconds < 30)
            throw new InvalidDataException("Config: 'registerExpirySeconds' must be at least 30.");
    }
}
