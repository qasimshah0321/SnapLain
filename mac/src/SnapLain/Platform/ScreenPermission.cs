using System.Runtime.InteropServices;

namespace SnapLain.Platform;

/// <summary>
/// macOS's Screen Recording permission (System Settings › Privacy &amp; Security › Screen &amp; System Audio
/// Recording). Without it, captures show only the desktop and SnapLain's own windows.
/// </summary>
public static class ScreenPermission
{
    const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    const string SettingsUrl = "x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture";

    public static bool IsGranted => !OperatingSystem.IsMacOS() || CGPreflightScreenCaptureAccess();

    /// <summary>Shows macOS's own permission prompt (only the first time SnapLain asks); returns whether access is granted.</summary>
    public static bool Request() => !OperatingSystem.IsMacOS() || CGRequestScreenCaptureAccess();

    public static void OpenSettings() => MacShell.Open(SettingsUrl);

    [DllImport(CoreGraphics)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool CGPreflightScreenCaptureAccess();

    [DllImport(CoreGraphics)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool CGRequestScreenCaptureAccess();
}
