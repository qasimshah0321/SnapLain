using System.Runtime.InteropServices;
using Avalonia.Threading;
using SnapLain.Settings;

namespace SnapLain.Platform;

/// <summary>
/// The system-wide capture shortcut, through Carbon's RegisterEventHotKey: it works while another app is in
/// front and needs no Accessibility permission. Does nothing (and reports failure) on other systems.
/// </summary>
public sealed class GlobalHotkey : IDisposable
{
    const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";
    const uint EventClassKeyboard = 0x6B657962; // 'keyb'
    const uint EventHotKeyPressed = 5;
    const uint Signature = 0x50585241;          // 'PXRA'

    // Carbon keeps a raw pointer to the callback, so the delegate must outlive every registration.
    static readonly EventHandlerProc Callback = OnHotkeyEvent;
    static GlobalHotkey? s_current;

    IntPtr _handler, _hotkey;

    public event Action? Pressed;

    /// <summary>Makes <paramref name="hotkey"/> the shortcut. Returns false if macOS refuses it (another app owns it).</summary>
    public bool Register(Hotkey hotkey)
    {
        if (!OperatingSystem.IsMacOS() || !MacKeyCodes.TryGet(hotkey.Key, out uint keyCode))
            return false;
        if (_handler == IntPtr.Zero)
        {
            var types = new[] { new EventTypeSpec { EventClass = EventClassKeyboard, EventKind = EventHotKeyPressed } };
            if (InstallEventHandler(GetApplicationEventTarget(), Marshal.GetFunctionPointerForDelegate(Callback),
                    (uint)types.Length, types, IntPtr.Zero, out _handler) != 0)
                return false;
        }
        s_current = this;

        Unregister();
        var id = new EventHotKeyID { Signature = Signature, Id = 1 };
        if (RegisterEventHotKey(keyCode, hotkey.CarbonModifiers, id, GetApplicationEventTarget(), 0, out _hotkey) == 0)
            return true;
        _hotkey = IntPtr.Zero;
        return false;
    }

    public void Unregister()
    {
        if (_hotkey == IntPtr.Zero)
            return;
        UnregisterEventHotKey(_hotkey);
        _hotkey = IntPtr.Zero;
    }

    public void Dispose()
    {
        Unregister();
        if (_handler != IntPtr.Zero)
        {
            RemoveEventHandler(_handler);
            _handler = IntPtr.Zero;
        }
    }

    static int OnHotkeyEvent(IntPtr nextHandler, IntPtr theEvent, IntPtr userData)
    {
        Dispatcher.UIThread.Post(() => s_current?.Pressed?.Invoke());
        return 0; // noErr
    }

    delegate int EventHandlerProc(IntPtr nextHandler, IntPtr theEvent, IntPtr userData);

    [StructLayout(LayoutKind.Sequential)]
    struct EventTypeSpec
    {
        public uint EventClass;
        public uint EventKind;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EventHotKeyID
    {
        public uint Signature;
        public uint Id;
    }

    [DllImport(Carbon)] static extern IntPtr GetApplicationEventTarget();
    [DllImport(Carbon)] static extern int InstallEventHandler(IntPtr target, IntPtr handler, uint numTypes, EventTypeSpec[] typeList, IntPtr userData, out IntPtr handlerRef);
    [DllImport(Carbon)] static extern int RemoveEventHandler(IntPtr handlerRef);
    [DllImport(Carbon)] static extern int RegisterEventHotKey(uint keyCode, uint modifiers, EventHotKeyID id, IntPtr target, uint options, out IntPtr hotKeyRef);
    [DllImport(Carbon)] static extern int UnregisterEventHotKey(IntPtr hotKeyRef);
}
