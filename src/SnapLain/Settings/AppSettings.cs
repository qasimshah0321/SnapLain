using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SnapLain.Settings;

/// <summary>What happens to a screenshot once it's taken. Every choice keeps it in Recent captures.</summary>
public enum AfterCapture
{
    /// <summary>Open it in the editor (as always).</summary>
    Edit,
    /// <summary>Copy it to the clipboard, ready to paste.</summary>
    Copy,
    /// <summary>Only keep it in Recent captures.</summary>
    Save,
    /// <summary>Pin it on top of every window.</summary>
    Pin,
}

/// <summary>User preferences, kept in %AppData%\SnapLain\settings.json.</summary>
public sealed class AppSettings
{
    /// <summary>Where captures are kept; null means the default (Pictures\SnapLain Screenshots).</summary>
    public string? CaptureFolder { get; set; }

    public Hotkey CaptureHotkey { get; set; } = Hotkey.Default;

    /// <summary>Starts a screen recording, or stops the one running.</summary>
    public Hotkey RecordHotkey { get; set; } = Hotkey.DefaultRecord;

    /// <summary>Count down 3 seconds before recording starts; chosen on the recording bar.</summary>
    public bool RecordCountdown { get; set; } = true;

    public Hotkey GetHotkey(HotkeyKind kind) => kind == HotkeyKind.Capture ? CaptureHotkey : RecordHotkey;

    public void SetHotkey(HotkeyKind kind, Hotkey hotkey)
    {
        if (kind == HotkeyKind.Capture)
            CaptureHotkey = hotkey;
        else
            RecordHotkey = hotkey;
    }

    /// <summary>Screen recordings include the microphone (your voice); chosen on the recording bar.</summary>
    public bool RecordMicrophone { get; set; } = true;

    /// <summary>Screen recordings include what the computer plays; chosen on the recording bar.</summary>
    public bool RecordSystemSound { get; set; } = true;

    /// <summary>The microphone goes through <see cref="Capture.Recording.NoiseReducer"/>: fans, hum and hiss turned down.</summary>
    public bool ReduceNoise { get; set; } = true;

    /// <summary>A magnifier and crosshair follow the pointer while choosing what to capture (M switches it).</summary>
    public bool ShowMagnifier { get; set; } = true;

    /// <summary>Frames a second in screen recordings: 30, or 60 for smooth scrolling and animation.</summary>
    public int RecordFramesPerSecond { get; set; } = 30;

    /// <summary>Detail against file size in screen recordings.</summary>
    public Capture.Recording.VideoQuality RecordQuality { get; set; } = Capture.Recording.VideoQuality.Standard;

    /// <summary>People with a meeting link ask to join, and the host lets them in (a waiting room).</summary>
    public bool MeetingsAskToJoin { get; set; } = true;

    /// <summary>The user's personal meeting room at Daily (the same link every time), once made.</summary>
    public string? PersonalRoomName { get; set; }
    public string? PersonalRoomUrl { get; set; }

    /// <summary>The Daily API key for meetings, encrypted for this Windows user (see Meetings.MeetingKey).</summary>
    public string? MeetingKeyProtected { get; set; }

    /// <summary>A soft yellow circle behind the pointer in recordings.</summary>
    public bool CursorHighlight { get; set; }

    /// <summary>Keyboard shortcuts show at the bottom of recordings (only shortcuts, never typing).</summary>
    public bool ShowKeystrokes { get; set; }

    /// <summary>A ring spreads from each click in recordings (red for left, blue for right).</summary>
    public bool ClickRings { get; set; } = true;

    /// <summary>Screen recordings show the webcam in a bubble, drawn into the video where the bubble sits.</summary>
    public bool RecordCamera { get; set; }

    /// <summary>The camera's device path (<see cref="Capture.Recording.CameraDevice.Id"/>); null for the first one.</summary>
    public string? CameraId { get; set; }

    public Capture.Recording.CameraShape CameraShape { get; set; } = Capture.Recording.CameraShape.Rounded;

    public Capture.Recording.CameraSize CameraSize { get; set; } = Capture.Recording.CameraSize.Medium;

    /// <summary>Flip the camera left to right, as in a mirror (how people expect to see themselves).</summary>
    public bool CameraMirror { get; set; } = true;

    /// <summary>What shows behind you in the camera bubble: as it is, blurred, or replaced.</summary>
    public Capture.Recording.CameraBackground CameraBackground { get; set; } = Capture.Recording.CameraBackground.None;

    /// <summary>The picture behind you when <see cref="CameraBackground"/> is Picture.</summary>
    public string? CameraBackgroundPicture { get; set; }

    /// <summary>Where the bubble was last left, 0–1 across the recording area (1, 1 is the bottom-right corner).</summary>
    public double CameraX { get; set; } = 1;
    public double CameraY { get; set; } = 1;

    /// <summary>What happens to a screenshot once it's taken.</summary>
    public AfterCapture AfterCapture { get; set; } = AfterCapture.Edit;

    /// <summary>The last area captured or recorded, in screen pixels (X, Y, width, height), for "the same area again".</summary>
    public int[]? LastCaptureArea { get; set; }

    /// <summary>Seconds a delayed capture waits, to open a menu or hover over something first.</summary>
    public int CaptureDelaySeconds { get; set; } = 3;

    public static readonly int[] CaptureDelayChoices = { 1, 2, 3, 5, 10 };

    /// <summary>The microphone's endpoint ID (<see cref="Native.CoreAudio.AudioDevice.Id"/>); null for the Windows default.</summary>
    public string? MicrophoneId { get; set; }

    /// <summary>Look for a newer SnapLain on GitHub once a day (not for the Store package, which the Store updates).</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>When updates were last looked for, in UTC.</summary>
    public DateTime? LastUpdateCheck { get; set; }

    /// <summary>Whether the "still running in the notification area" hint has been shown once.</summary>
    public bool TrayHintShown { get; set; }

    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SnapLain", "settings.json");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static AppSettings Current { get; } = Load();

    /// <summary>
    /// Moves the data folder of the app's previous name to the current one, once.
    /// Does nothing if the new folder already exists.
    /// </summary>
    static void MigrateLegacyData()
    {
        string current = Path.GetDirectoryName(FilePath)!;
        string legacy = Path.Combine(Path.GetDirectoryName(current)!, "Pixora");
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
