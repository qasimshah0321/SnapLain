using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pixora.Settings;

/// <summary>User preferences, kept in ~/Library/Application Support/Pixora/settings.json.</summary>
public sealed class AppSettings
{
    /// <summary>Where captures are kept; null means the default (~/Pictures/Pixora Screenshots).</summary>
    public string? CaptureFolder { get; set; }

    public Hotkey CaptureHotkey { get; set; } = Hotkey.Default;

    /// <summary>Whether the "still running in the menu bar" hint has been shown once.</summary>
    public bool TrayHintShown { get; set; }

    // When this build is started on Windows for UI work it must not touch the Windows app's own settings file.
    static readonly string FilePath = OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "Pixora", "settings.json")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pixora-mac-dev", "settings.json");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static AppSettings Current { get; } = Load();

    static AppSettings Load()
    {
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
