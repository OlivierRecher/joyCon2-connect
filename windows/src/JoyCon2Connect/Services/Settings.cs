using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace JoyCon2Connect.Services;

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

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "JoyCon2Connect", "settings.json");

    public static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* settings are best effort */ }
    }
}

/// <summary>Start with Windows through HKCU\...\Run (no admin rights needed).</summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "JoyCon2Connect";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(Name) is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue(Name, $"\"{Environment.ProcessPath}\" --minimized");
            else key.DeleteValue(Name, false);
        }
    }
}
