using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JoyCon2Connect.Linux.Services;

/// <summary>Same settings as the Windows app, stored in $XDG_CONFIG_HOME/joycon2-connect/settings.json.</summary>
public sealed record AppSettings
{
    /// <summary>Merge a left and a right Joy-Con into one controller, like the console does.</summary>
    public bool AutoPairJoyCons { get; init; } = true;
    /// <summary>Store this PC in the controller after SYNC so any button reconnects it.</summary>
    public bool RememberControllers { get; init; } = true;
    public bool VirtualGamepad { get; init; } = true;
    public bool DsuServer { get; init; } = true;
    public double DeadZone { get; init; } = 0.08;
    public double RumbleStrength { get; init; } = 0.7;
    /// <summary>Label-based layout (A sends A) instead of positional.</summary>
    public bool NintendoLayout { get; init; }
    public double MouseSensitivity { get; init; } = 0.35;
    /// <summary>Desktop notifications when a controller connects or comes back.</summary>
    public bool Notifications { get; init; } = true;

    public static string DirectoryPath
    {
        get
        {
            var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (string.IsNullOrEmpty(config))
                config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            return Path.Combine(config, "joycon2-connect");
        }
    }

    public static string FilePath => Path.Combine(DirectoryPath, "settings.json");

    public static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize(File.ReadAllText(FilePath), SettingsJson.Default.AppSettings) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, SettingsJson.Default.AppSettings));
        }
        catch { /* settings are best effort */ }
    }

    // MARK: Command-line editing (joycon2-connect set <clé> <valeur>)

    public sealed record Key(string Name, string Description, Func<AppSettings, string> Get, Func<AppSettings, string, AppSettings?> Set);

    public static readonly IReadOnlyList<Key> Keys =
    [
        BoolKey("auto-pair-joycons", "associer un Joy-Con G et un D en une manette", s => s.AutoPairJoyCons, (s, v) => s with { AutoPairJoyCons = v }),
        BoolKey("remember-controllers", "mémoriser ce PC dans la manette (réveil par un bouton)", s => s.RememberControllers, (s, v) => s with { RememberControllers = v }),
        BoolKey("virtual-gamepad", "manette Xbox 360 virtuelle (uinput)", s => s.VirtualGamepad, (s, v) => s with { VirtualGamepad = v }),
        BoolKey("dsu-server", "serveur DSU 127.0.0.1:26760 (gyroscope pour émulateurs)", s => s.DsuServer, (s, v) => s with { DsuServer = v }),
        BoolKey("nintendo-layout", "disposition Nintendo (A envoie A) au lieu de positionnelle", s => s.NintendoLayout, (s, v) => s with { NintendoLayout = v }),
        BoolKey("notifications", "notifications du bureau", s => s.Notifications, (s, v) => s with { Notifications = v }),
        NumberKey("dead-zone", "zone morte des sticks", 0, 0.5, s => s.DeadZone, (s, v) => s with { DeadZone = v }),
        NumberKey("rumble-strength", "intensité des vibrations", 0, 1, s => s.RumbleStrength, (s, v) => s with { RumbleStrength = v }),
        NumberKey("mouse-sensitivity", "sensibilité du mode souris", 0.05, 3, s => s.MouseSensitivity, (s, v) => s with { MouseSensitivity = v }),
    ];

    private static Key BoolKey(string name, string description, Func<AppSettings, bool> get, Func<AppSettings, bool, AppSettings> set) =>
        new(name, description, s => get(s) ? "oui" : "non", (s, text) => ParseBool(text) is { } b ? set(s, b) : null);

    private static Key NumberKey(string name, string description, double min, double max,
        Func<AppSettings, double> get, Func<AppSettings, double, AppSettings> set) =>
        new($"{name}", $"{description} ({min.ToString(CultureInfo.InvariantCulture)}–{max.ToString(CultureInfo.InvariantCulture)})",
            s => get(s).ToString("0.###", CultureInfo.InvariantCulture),
            (s, text) => double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= min && v <= max
                ? set(s, v) : null);

    public static bool? ParseBool(string text) => text.Trim().ToLowerInvariant() switch
    {
        "1" or "true" or "on" or "oui" or "yes" or "o" or "y" => true,
        "0" or "false" or "off" or "non" or "no" or "n" => false,
        _ => null,
    };
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJson : JsonSerializerContext;
