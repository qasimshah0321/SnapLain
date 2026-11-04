using System.Diagnostics;

namespace SnapLain.Platform;

/// <summary>
/// macOS services reached through the system's command-line tools (open, osascript), so no Objective-C
/// bindings are needed. On other systems (UI work on Windows) the Finder actions fall back to Explorer and
/// the rest report that they are unavailable.
/// </summary>
public static class MacShell
{
    /// <summary>The enclosing SnapLain.app when running from a bundle; null for a plain build output folder.</summary>
    public static string? AppBundlePath
    {
        get
        {
            // …/SnapLain.app/Contents/MacOS/SnapLain
            var macOS = Path.GetDirectoryName(Environment.ProcessPath);
            var bundle = Path.GetDirectoryName(Path.GetDirectoryName(macOS));
            return bundle is not null && bundle.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? bundle : null;
        }
    }

    /// <summary>Opens a folder in Finder, a file in its default app, or a URL in the browser.</summary>
    public static void Open(string target)
    {
        if (OperatingSystem.IsMacOS())
            Start("/usr/bin/open", target);
        else
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    /// <summary>Shows the file selected in a Finder window.</summary>
    public static void Reveal(string path)
    {
        if (OperatingSystem.IsMacOS())
            Start("/usr/bin/open", "-R", path);
        else if (OperatingSystem.IsWindows())
            Process.Start("explorer.exe", $"/select,\"{path}\"");
    }

    /// <summary>Opens the file in a specific app (by name, e.g. "Preview"). Returns false if macOS couldn't.</summary>
    public static async Task<bool> OpenWithAsync(string app, string path) =>
        OperatingSystem.IsMacOS() && await RunAsync("/usr/bin/open", "-a", app, path) == 0;

    /// <summary>Opens an app by bundle identifier. Returns false if it isn't installed.</summary>
    public static async Task<bool> OpenAppAsync(string bundleId) =>
        OperatingSystem.IsMacOS() && await RunAsync("/usr/bin/open", "-b", bundleId) == 0;

    /// <summary>Puts a PNG file on the clipboard as an image. Returns false if it couldn't.</summary>
    public static async Task<bool> CopyPngAsync(string path) =>
        OperatingSystem.IsMacOS() && await AppleScriptAsync(
            "set the clipboard to (read (POSIX file (item 1 of argv)) as «class PNGf»)", path) == 0;

    /// <summary>A notification in Notification Center.</summary>
    public static void Notify(string title, string text)
    {
        if (OperatingSystem.IsMacOS())
            _ = AppleScriptAsync("display notification (item 2 of argv) with title (item 1 of argv)", title, text);
    }

    /// <summary>
    /// A new message in Apple Mail with the file attached. The first time, macOS asks whether SnapLain may
    /// control Mail. Returns false if Mail couldn't be reached (not set up, or permission refused).
    /// </summary>
    public static async Task<bool> MailWithAttachmentAsync(string subject, string path) =>
        OperatingSystem.IsMacOS() && await AppleScriptAsync(
            """
            tell application "Mail"
                set newMessage to make new outgoing message with properties {subject:(item 1 of argv), visible:true}
                tell newMessage to make new attachment with properties {file name:(POSIX file (item 2 of argv))} at after the last paragraph of content
                activate
            end tell
            """, subject, path) == 0;

    /// <summary>Runs an AppleScript body with the given strings as argv, so nothing needs quoting.</summary>
    static Task<int> AppleScriptAsync(string body, params string[] args)
    {
        var all = new List<string>();
        foreach (string line in ("on run argv\n" + body + "\nend run").Split('\n'))
        {
            all.Add("-e");
            all.Add(line);
        }
        all.AddRange(args);
        return RunAsync("/usr/bin/osascript", all.ToArray());
    }

    static void Start(string file, params string[] args) => _ = RunAsync(file, args);

    /// <summary>Runs a tool and returns its exit code (-1 if it couldn't start).</summary>
    public static async Task<int> RunAsync(string file, params string[] args)
    {
        var info = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (string arg in args)
            info.ArgumentList.Add(arg);
        try
        {
            using var process = Process.Start(info)!;
            var drainOut = process.StandardOutput.ReadToEndAsync();
            var drainError = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            await Task.WhenAll(drainOut, drainError);
            return process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return -1;
        }
    }
}
