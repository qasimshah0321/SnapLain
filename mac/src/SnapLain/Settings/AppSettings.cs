using System.Text.Json;
using System.Text.Json.Serialization;

namespace SnapLain.Settings;

/// <summary>User preferences, kept in ~/Library/Application Support/SnapLain/settings.json.</summary>
public sealed class AppSettings
{
    /// <summary>Where captures are kept; null means the default (~/Pictures/SnapLain Screenshots).</summary>
    public string? CaptureFolder { get; set; }

    public Hotkey CaptureHotkey { get; set; } = Hotkey.Default;

    /// <summary>Whether the "still running in the menu bar" hint has been shown once.</summary>
    public bool TrayHintShown { get; set; }

    // When this build is started on Windows for UI work it must not touch the Windows app's own settings file.
    static readonly string FilePath = OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "SnapLain", "settings.json")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SnapLain-mac-dev", "settings.json");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static AppSettings Current { get; } = Load();

    /// <summary>
    /// Moves the data folder of the app's previous name to the current one, once.
    /// Does nothing if the new folder already exists.
    /// </summary>
    static void MigrateLegacyData()
    {
        string current = Path.GetDirectoryName(FilePath)!;
        string legacy = Path.Combine(Path.GetDirectoryName(current)!, OperatingSystem.IsMacOS() ? "Pixora" : "Pixora-mac-dev");
        if (!Directory.Exists(legacy) || Directory.Exists(current))
            return;
        try
        {
            Directory.Move(legacy, current);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left in place; the app starts with defaults rather than failing.
        }
    }

    static AppSettings Load()
    {
        MigrateLegacyData();
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Unreadable or corrupt: fall back to defaults; the next save rewrites the file.
        }
        return new AppSettings();
    }

    /// <summary>Writes the settings; returns false if the file couldn't be written.</summary>
    public bool Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
