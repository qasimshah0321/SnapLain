using Microsoft.Win32;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using static SnapLain.Native.NativeMethods;

namespace SnapLain.Settings;

/// <summary>
/// Starting SnapLain when the user signs in (the list Windows shows in Settings › Apps › Startup and in
/// Task Manager). Started that way, SnapLain goes straight to the tray. The setup-exe install uses the
/// per-user Run key; the Microsoft Store (MSIX) install can't, and uses the package's declared startup task.
/// </summary>
public static class StartupRegistration
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    const string ValueName = "SnapLain";
    /// <summary>The Run value written before the app was renamed from Pixora.</summary>
    const string LegacyValueName = "Pixora";

    /// <summary>TaskId of the windows.startupTask extension in installer/msix/AppxManifest.xml.</summary>
    const string StartupTaskId = "SnapLainStartup";

    /// <summary>Command-line flag for a sign-in start: no splash, no window, just the tray icon.</summary>
    public const string BackgroundArgument = "--background";

    static string Command => $"\"{Environment.ProcessPath}\" {BackgroundArgument}";

    /// <summary>Running from an MSIX package (the Microsoft Store build).</summary>
    public static bool IsPackaged { get; } = DetectPackage();

    static bool DetectPackage()
    {
        uint length = 0;
        return GetCurrentPackageFullName(ref length, null) != APPMODEL_ERROR_NO_PACKAGE;
    }

    /// <summary>
    /// Started by Windows at sign-in: the Run key passes <see cref="BackgroundArgument"/>; a packaged
    /// startup task can't pass arguments, so it shows up as the activation kind instead.
    /// </summary>
    public static bool IsSignInStart(string[] args)
    {
        if (args.Contains(BackgroundArgument))
            return true;
        if (!IsPackaged)
            return false;
        try
        {
            return AppInstance.GetActivatedEventArgs()?.Kind == ActivationKind.StartupTask;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Registered, and not switched off in Windows' Startup apps.</summary>
    public static bool IsEnabled
    {
        get
        {
            if (IsPackaged)
                return GetStartupTask().State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;

            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            if (run?.GetValue(ValueName) is not string)
                return false;
            // Once the entry is toggled in Startup apps, Windows keeps a flag here; an odd first byte means off.
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            return approved?.GetValue(ValueName) is not byte[] { Length: > 0 } flags || (flags[0] & 1) == 0;
        }
    }

    /// <summary>Turns sign-in start on or off. Throws UnauthorizedAccessException/SecurityException if Windows refuses.</summary>
    public static void SetEnabled(bool enabled)
    {
        if (IsPackaged)
        {
            SetStartupTaskEnabled(enabled);
            return;
        }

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

    /// <summary>Keeps the registered command pointing at this exe if SnapLain has moved since it was turned on.</summary>
    public static void RefreshPath()
    {
        if (IsPackaged)
            return; // the startup task follows the package; there is no path to keep up to date
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (run is null)
                return;
            // Carry a sign-in start set up under the old name over, keeping an "off" from Startup apps.
            if (run.GetValue(LegacyValueName) is string)
            {
                run.SetValue(ValueName, Command);
                run.DeleteValue(LegacyValueName, throwOnMissingValue: false);
                using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
                if (approved?.GetValue(LegacyValueName) is byte[] flags)
                {
                    approved.SetValue(ValueName, flags, RegistryValueKind.Binary);
                    approved.DeleteValue(LegacyValueName, throwOnMissingValue: false);
                }
            }
            if (run.GetValue(ValueName) is string current && current != Command)
                run.SetValue(ValueName, Command);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Left as it is; the Settings switch reports problems when the user changes it.
        }
    }

    static StartupTask GetStartupTask() => StartupTask.GetAsync(StartupTaskId).AsTask().GetAwaiter().GetResult();

    static void SetStartupTaskEnabled(bool enabled)
    {
        var task = GetStartupTask();
        if (!enabled)
        {
            task.Disable();
            return;
        }
        var state = task.RequestEnableAsync().AsTask().GetAwaiter().GetResult();
        // Once the user turns SnapLain off in Startup apps (or policy does), only they can turn it back on there.
        if (state is StartupTaskState.DisabledByUser)
            throw new UnauthorizedAccessException("it's switched off in Settings › Apps › Startup; turn SnapLain on there.");
        if (state is StartupTaskState.DisabledByPolicy)
            throw new UnauthorizedAccessException("startup apps are turned off by your organization's policy.");
    }
}
