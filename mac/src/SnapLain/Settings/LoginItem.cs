using System.Security;
using SnapLain.Platform;

namespace SnapLain.Settings;

/// <summary>
/// Starting SnapLain when the user logs in, through a per-user LaunchAgent (listed in System Settings ›
/// General › Login Items). Started that way, SnapLain goes straight to the menu bar.
/// </summary>
public static class LoginItem
{
    const string Label = "io.github.qasimshah0321.snaplain";
    /// <summary>The agent written before the app was renamed from Pixora.</summary>
    const string LegacyLabel = "io.github.qasimshah0321.pixora";

    /// <summary>Command-line flag for a login start: no splash, no window, just the menu-bar icon.</summary>
    public const string BackgroundArgument = "--background";

    static string PlistPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Library", "LaunchAgents", Label + ".plist");

    public static bool IsSignInStart(string[] args) => args.Contains(BackgroundArgument);

    public static bool IsSupported => OperatingSystem.IsMacOS();

    public static bool IsEnabled => IsSupported && File.Exists(PlistPath);

    /// <summary>Turns login start on or off. Throws IOException/UnauthorizedAccessException if the file can't be written.</summary>
    public static void SetEnabled(bool enabled)
    {
        if (!IsSupported)
            return;
        if (!enabled)
        {
            File.Delete(PlistPath);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(PlistPath)!);
        File.WriteAllText(PlistPath, BuildPlist());
    }

    /// <summary>Keeps the agent pointing at this copy of SnapLain if the app has moved since it was turned on.</summary>
    public static void RefreshPath()
    {
        try
        {
            // Carry a login start set up under the old name over to the new agent.
            string legacy = Path.Combine(Path.GetDirectoryName(PlistPath)!, LegacyLabel + ".plist");
            if (IsSupported && File.Exists(legacy))
            {
                File.Delete(legacy);
                SetEnabled(true);
            }
            if (!IsEnabled)
                return;
            string plist = BuildPlist();
            if (File.ReadAllText(PlistPath) != plist)
                File.WriteAllText(PlistPath, plist);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left as it is; the Settings switch reports problems when the user changes it.
        }
    }

    /// <summary>Launches through `open` so macOS treats it as a normal app launch (one copy, Dock icon, permissions).</summary>
    static string BuildPlist()
    {
        string[] command = MacShell.AppBundlePath is string bundle
            ? new[] { "/usr/bin/open", "-g", "-a", bundle, "--args", BackgroundArgument }
            : new[] { Environment.ProcessPath!, BackgroundArgument };
        string arguments = string.Concat(command.Select(a => $"\n        <string>{SecurityElement.Escape(a)}</string>"));
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>Label</key>
                <string>{Label}</string>
                <key>ProgramArguments</key>
                <array>{arguments}
                </array>
                <key>RunAtLoad</key>
                <true/>
                <key>ProcessType</key>
                <string>Interactive</string>
            </dict>
            </plist>

            """;
    }
}
