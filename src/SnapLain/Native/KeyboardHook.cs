using System.Runtime.InteropServices;

namespace SnapLain.Native;

/// <summary>
/// Hears key presses anywhere on the desktop (a low-level keyboard hook) while it exists, like <see cref="MouseHook"/>:
/// on its own thread with its own message loop, never blocking or changing a key. Only the virtual-key code of
/// each press is reported; deciding what may be shown is up to the caller.
/// </summary>
public sealed class KeyboardHook : IDisposable
{
    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104, WM_QUIT = 0x0012;

    readonly Action<int> _pressed;
    readonly Thread _thread;
    readonly ManualResetEventSlim _ready = new();
    LowLevelKeyboardProc? _proc; // kept alive while hooked
    uint _threadId;

    /// <param name="pressed">Called with the virtual-key code of each key going down (repeats included).</param>
    public KeyboardHook(Action<int> pressed)
    {
        _pressed = pressed;
        _thread = new Thread(Run) { IsBackground = true, Name = "SnapLain keyboard hook" };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(2));
    }

    void Run()
    {
        _threadId = GetCurrentThreadId();
        _proc = Hook;
        IntPtr hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
        _ready.Set();
        if (hook == IntPtr.Zero)
            return; // no keys heard; recording goes on without them
        try
        {
            while (GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
        }
        finally
        {
            UnhookWindowsHookEx(hook);
        }
    }

    IntPtr Hook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && (int)wParam is WM_KEYDOWN or WM_SYSKEYDOWN)
        {
            var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            try
            {
                _pressed((int)info.VkCode);
            }
            catch (Exception)
            {
                // A handler problem mustn't stop the keyboard working.
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    /// <summary>Whether a key is held down right now (for Ctrl, Alt, Shift and Win while another key is pressed).</summary>
    public static bool IsDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    /// <summary>The character a key types without modifiers (for punctuation keys), or '\0'.</summary>
    public static char CharOf(int virtualKey) => (char)(MapVirtualKey((uint)virtualKey, 2) & 0x7FFF);

    public void Dispose()
    {
        if (_threadId != 0)
            PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(TimeSpan.FromSeconds(1));
        _ready.Dispose();
    }

    delegate IntPtr LowLevelKeyboardProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct KBDLLHOOKSTRUCT
    {
        public uint VkCode, ScanCode, Flags, Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MSG
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam, LParam;
        public uint Time;
        public int X, Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG message, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG message);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG message);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint threadId, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int virtualKey);
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
}
