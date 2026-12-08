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
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>Reads and validates; throws if the file cannot be used as it is.</summary>
    public static WatcherConfig Load(string path)
    {
        var cfg = Read(path);
        cfg.Validate();
        return cfg;
    }

    /// <summary>Reads without validating, so a half-filled file can still pre-fill the settings window.</summary>
    public static WatcherConfig Read(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"Config file not found: {path}");

        return JsonSerializer.Deserialize<WatcherConfig>(File.ReadAllText(path), Options)
               ?? throw new InvalidDataException($"Could not parse {path}");
    }

    public WatcherConfig Clone() => (WatcherConfig)MemberwiseClone();

    /// <summary>Writes via a temporary file so a crash mid-write cannot leave a broken config.</summary>
    public void Save(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Messages are shown to the user as they are, so they name the field, not the JSON key.</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Extension))
            throw new InvalidDataException("Enter this PC's extension number.");
        if (Extension.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')))
            throw new InvalidDataException("The extension can only contain letters, digits, '-', '_' and '.'.");
        if (string.IsNullOrWhiteSpace(Password))
            throw new InvalidDataException("Enter the password for this extension.");
        if (string.IsNullOrWhiteSpace(Server))
            throw new InvalidDataException("Enter the PBX address.");
        if (Uri.CheckHostName(Server) is not (UriHostNameType.IPv4 or UriHostNameType.Dns))
            throw new InvalidDataException("The PBX address must be an IP address or host name, such as 192.168.2.79.");
        if (ServerPort is < 1 or > 65535)
            throw new InvalidDataException("The PBX port must be between 1 and 65535.");
        if (LocalPort is < 0 or > 65535)
            throw new InvalidDataException("The local port must be between 0 and 65535.");
        if (RegisterExpirySeconds < 30)
            throw new InvalidDataException("The registration time must be at least 30 seconds.");
    }
}
