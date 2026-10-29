using Microsoft.Win32;

namespace Pixora.Settings;

/// <summary>
/// Starting Pixora when the user signs in, through the per-user Run key (the list Windows shows in
/// Settings › Apps › Startup and in Task Manager). Started that way, Pixora goes straight to the tray.
/// </summary>
public static class StartupRegistration
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    const string ValueName = "Pixora";

    /// <summary>Command-line flag for a sign-in start: no splash, no window, just the tray icon.</summary>
    public const string BackgroundArgument = "--background";

    static string Command => $"\"{Environment.ProcessPath}\" {BackgroundArgument}";

    /// <summary>Registered, and not switched off in Windows' Startup apps.</summary>
    public static bool IsEnabled
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            if (run?.GetValue(ValueName) is not string)
                return false;
            // Once the entry is toggled in Startup apps, Windows keeps a flag here; an odd first byte means off.
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            return approved?.GetValue(ValueName) is not byte[] { Length: > 0 } flags || (flags[0] & 1) == 0;
        }
    }

    /// <summary>Turns sign-in start on or off. Throws UnauthorizedAccessException/SecurityException if the registry refuses.</summary>
    public static void SetEnabled(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        if (!enabled)
        {
            run.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }
        run.SetValue(ValueName, Command);
        // Clear an earlier "off" from Startup apps, otherwise Windows would keep skipping the entry.
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
        approved?.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    /// <summary>Keeps the registered command pointing at this exe if Pixora has moved since it was turned on.</summary>
    public static void RefreshPath()
    {
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (run?.GetValue(ValueName) is string current && current != Command)
                run.SetValue(ValueName, Command);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Left as it is; the Settings switch reports problems when the user changes it.
        }
    }
}
