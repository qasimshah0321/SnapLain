using System.Runtime.InteropServices;

namespace SnapLain.Native;

/// <summary>
/// Hears mouse button presses anywhere on the desktop (a low-level mouse hook) while it exists. The hook runs
/// on its own thread with its own message loop, so it never waits on the UI; handlers run on that thread and
/// must be quick. Only where and which button is reported: nothing is changed or blocked.
/// </summary>
public sealed class MouseHook : IDisposable
{
    public enum Button { Left, Right, Middle }

    const int WH_MOUSE_LL = 14;
    const int WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204, WM_MBUTTONDOWN = 0x0207, WM_QUIT = 0x0012;

    readonly Action<int, int, Button> _pressed;
    readonly Thread _thread;
    readonly ManualResetEventSlim _ready = new();
    LowLevelMouseProc? _proc; // kept alive while hooked
    uint _threadId;

    /// <param name="pressed">Called with the screen position (physical pixels) and button of each press.</param>
    public MouseHook(Action<int, int, Button> pressed)
    {
        _pressed = pressed;
        _thread = new Thread(Run) { IsBackground = true, Name = "SnapLain mouse hook" };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(2));
    }

    void Run()
    {
        _threadId = GetCurrentThreadId();
        _proc = Hook;
        IntPtr hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
        _ready.Set();
        if (hook == IntPtr.Zero)
            return; // no clicks heard; recording goes on without them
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
        if (code >= 0)
        {
            int message = (int)wParam;
            Button? button = message switch
            {
                WM_LBUTTONDOWN => Button.Left,
                WM_RBUTTONDOWN => Button.Right,
                WM_MBUTTONDOWN => Button.Middle,
                _ => null,
            };
            if (button is { } pressed)
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                try
                {
                    _pressed(info.X, info.Y, pressed);
                }
                catch (Exception)
                {
                    // A handler problem mustn't stop the mouse working.
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    public void Dispose()
    {
        if (_threadId != 0)
            PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(TimeSpan.FromSeconds(1));
        _ready.Dispose();
    }

    delegate IntPtr LowLevelMouseProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct MSLLHOOKSTRUCT
    {
        public int X, Y;
        public uint MouseData, Flags, Time;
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
    static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG message, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG message);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG message);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint threadId, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
}
