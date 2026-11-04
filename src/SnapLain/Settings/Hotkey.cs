using System.Text.Json.Serialization;
using System.Windows.Input;
using static SnapLain.Native.NativeMethods;

namespace SnapLain.Settings;

/// <summary>What a global shortcut does.</summary>
public enum HotkeyKind { Capture, Record }

/// <summary>A global keyboard shortcut: modifier keys plus one key.</summary>
public readonly record struct Hotkey(ModifierKeys Modifiers, Key Key)
{
    public static readonly Hotkey Default = new(ModifierKeys.Control | ModifierKeys.Shift, Key.X);

    /// <summary>Start/stop screen recording. Not Ctrl+Shift+R, which browsers use to reload a page.</summary>
    public static readonly Hotkey DefaultRecord = new(ModifierKeys.Control | ModifierKeys.Alt, Key.R);

    public static Hotkey DefaultFor(HotkeyKind kind) => kind == HotkeyKind.Capture ? Default : DefaultRecord;

    /// <summary>
    /// A usable shortcut has a non-modifier key and at least one modifier, except for keys that are
    /// rarely typed (function keys, Print Screen, Pause, Scroll Lock), which may stand alone.
    /// </summary>
    [JsonIgnore]
    public bool IsValid => Key != Key.None && !IsModifierKey(Key) && (Modifiers != ModifierKeys.None || StandsAlone(Key));

    public static bool IsModifierKey(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
        or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;

    static bool StandsAlone(Key key) => key is Key.Snapshot or Key.Pause or Key.Scroll or (>= Key.F1 and <= Key.F24);

    [JsonIgnore]
    public uint NativeModifiers =>
        (Modifiers.HasFlag(ModifierKeys.Control) ? MOD_CONTROL : 0) |
        (Modifiers.HasFlag(ModifierKeys.Alt) ? MOD_ALT : 0) |
        (Modifiers.HasFlag(ModifierKeys.Shift) ? MOD_SHIFT : 0) |
        (Modifiers.HasFlag(ModifierKeys.Windows) ? MOD_WIN : 0);

    [JsonIgnore]
    public uint VirtualKey => (uint)KeyInterop.VirtualKeyFromKey(Key);

    public override string ToString() => string.Join("+", ModifierNames(Modifiers).Append(KeyName(Key)));

    /// <summary>The modifiers alone, for showing a shortcut while it is being typed ("Ctrl+Shift+…").</summary>
    public static string Partial(ModifierKeys modifiers) => string.Join("+", ModifierNames(modifiers).Append("…"));

    static IEnumerable<string> ModifierNames(ModifierKeys modifiers)
    {
        if (modifiers.HasFlag(ModifierKeys.Control)) yield return "Ctrl";
        if (modifiers.HasFlag(ModifierKeys.Alt)) yield return "Alt";
        if (modifiers.HasFlag(ModifierKeys.Shift)) yield return "Shift";
        if (modifiers.HasFlag(ModifierKeys.Windows)) yield return "Win";
    }

    static string KeyName(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => $"Num {key - Key.NumPad0}",
        Key.Snapshot => "Print Screen",
        Key.Scroll => "Scroll Lock",
        Key.Prior => "Page Up",
        Key.Next => "Page Down",
        Key.Return => "Enter",
        Key.Back => "Backspace",
        Key.OemMinus => "-",
        Key.OemPlus => "=",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemQuestion => "/",
        Key.OemSemicolon => ";",
        Key.OemQuotes => "'",
        Key.OemOpenBrackets => "[",
        Key.OemCloseBrackets => "]",
        Key.OemPipe => "\\",
        Key.OemTilde => "`",
        _ => key.ToString(),
    };
}
