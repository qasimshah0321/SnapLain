using System.Text.Json.Serialization;
using Avalonia.Input;
using SnapLain.Platform;

namespace SnapLain.Settings;

/// <summary>A global keyboard shortcut: modifier keys plus one key.</summary>
public readonly record struct Hotkey(KeyModifiers Modifiers, Key Key)
{
    /// <summary>⌃⇧X: free in macOS and in common apps (⌘⇧3/4/5 belong to the system's own screenshots).</summary>
    public static readonly Hotkey Default = new(KeyModifiers.Control | KeyModifiers.Shift, Key.X);

    /// <summary>
    /// A usable shortcut has a key macOS can register and at least one modifier, except for function keys,
    /// which may stand alone.
    /// </summary>
    [JsonIgnore]
    public bool IsValid => !IsModifierKey(Key) && MacKeyCodes.TryGet(Key, out _) && (Modifiers != KeyModifiers.None || StandsAlone(Key));

    public static bool IsModifierKey(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
        or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;

    static bool StandsAlone(Key key) => key is >= Key.F1 and <= Key.F20;

    /// <summary>Modifier flags in the form RegisterEventHotKey takes (cmdKey, shiftKey, optionKey, controlKey).</summary>
    [JsonIgnore]
    public uint CarbonModifiers =>
        (Modifiers.HasFlag(KeyModifiers.Meta) ? 0x0100u : 0) |
        (Modifiers.HasFlag(KeyModifiers.Shift) ? 0x0200u : 0) |
        (Modifiers.HasFlag(KeyModifiers.Alt) ? 0x0800u : 0) |
        (Modifiers.HasFlag(KeyModifiers.Control) ? 0x1000u : 0);

    /// <summary>In the order and symbols macOS menus use, e.g. ⌃⇧X.</summary>
    public override string ToString() => ModifierSymbols(Modifiers) + KeyName(Key);

    /// <summary>The modifiers alone, for showing a shortcut while it is being typed ("⌃⇧…").</summary>
    public static string Partial(KeyModifiers modifiers) => ModifierSymbols(modifiers) + "…";

    static string ModifierSymbols(KeyModifiers modifiers) =>
        (modifiers.HasFlag(KeyModifiers.Control) ? "⌃" : "") +
        (modifiers.HasFlag(KeyModifiers.Alt) ? "⌥" : "") +
        (modifiers.HasFlag(KeyModifiers.Shift) ? "⇧" : "") +
        (modifiers.HasFlag(KeyModifiers.Meta) ? "⌘" : "");

    static string KeyName(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        Key.Return => "↩",
        Key.Space => "Space",
        Key.Tab => "⇥",
        Key.Back => "⌫",
        Key.Delete => "⌦",
        Key.Escape => "⎋",
        Key.Left => "←",
        Key.Right => "→",
        Key.Up => "↑",
        Key.Down => "↓",
        Key.PageUp => "Page Up",
        Key.PageDown => "Page Down",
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
