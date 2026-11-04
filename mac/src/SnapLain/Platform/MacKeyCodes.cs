using Avalonia.Input;

namespace SnapLain.Platform;

/// <summary>Avalonia keys to macOS virtual key codes (kVK_* in Carbon's Events.h), for RegisterEventHotKey.</summary>
public static class MacKeyCodes
{
    static readonly Dictionary<Key, uint> Codes = new()
    {
        [Key.A] = 0x00, [Key.S] = 0x01, [Key.D] = 0x02, [Key.F] = 0x03, [Key.H] = 0x04, [Key.G] = 0x05,
        [Key.Z] = 0x06, [Key.X] = 0x07, [Key.C] = 0x08, [Key.V] = 0x09, [Key.B] = 0x0B, [Key.Q] = 0x0C,
        [Key.W] = 0x0D, [Key.E] = 0x0E, [Key.R] = 0x0F, [Key.Y] = 0x10, [Key.T] = 0x11, [Key.O] = 0x1F,
        [Key.U] = 0x20, [Key.I] = 0x22, [Key.P] = 0x23, [Key.L] = 0x25, [Key.J] = 0x26, [Key.K] = 0x28,
        [Key.N] = 0x2D, [Key.M] = 0x2E,
        [Key.D1] = 0x12, [Key.D2] = 0x13, [Key.D3] = 0x14, [Key.D4] = 0x15, [Key.D6] = 0x16, [Key.D5] = 0x17,
        [Key.D9] = 0x19, [Key.D7] = 0x1A, [Key.D8] = 0x1C, [Key.D0] = 0x1D,
        [Key.OemPlus] = 0x18, [Key.OemMinus] = 0x1B, [Key.OemCloseBrackets] = 0x1E, [Key.OemOpenBrackets] = 0x21,
        [Key.OemQuotes] = 0x27, [Key.OemSemicolon] = 0x29, [Key.OemPipe] = 0x2A, [Key.OemComma] = 0x2B,
        [Key.OemQuestion] = 0x2C, [Key.OemPeriod] = 0x2F, [Key.OemTilde] = 0x32,
        [Key.Return] = 0x24, [Key.Tab] = 0x30, [Key.Space] = 0x31, [Key.Back] = 0x33, [Key.Escape] = 0x35,
        [Key.Delete] = 0x75, [Key.Home] = 0x73, [Key.End] = 0x77, [Key.PageUp] = 0x74, [Key.PageDown] = 0x79,
        [Key.Left] = 0x7B, [Key.Right] = 0x7C, [Key.Down] = 0x7D, [Key.Up] = 0x7E,
        [Key.F1] = 0x7A, [Key.F2] = 0x78, [Key.F3] = 0x63, [Key.F4] = 0x76, [Key.F5] = 0x60, [Key.F6] = 0x61,
        [Key.F7] = 0x62, [Key.F8] = 0x64, [Key.F9] = 0x65, [Key.F10] = 0x6D, [Key.F11] = 0x67, [Key.F12] = 0x6F,
        [Key.F13] = 0x69, [Key.F14] = 0x6B, [Key.F15] = 0x71, [Key.F16] = 0x6A, [Key.F17] = 0x40, [Key.F18] = 0x4F,
        [Key.F19] = 0x50, [Key.F20] = 0x5A,
    };

    public static bool TryGet(Key key, out uint code) => Codes.TryGetValue(key, out code);
}
