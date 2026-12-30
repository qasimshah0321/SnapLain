using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

// Every DLL SnapLain calls directly is part of Windows: load it from System32 only, never from the app's or current folder.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace SnapLain.Native;

/// <summary>
/// Opens File Explorer by its full path. Given just "explorer.exe", Windows looks in the current folder before its own,
/// so a program of that name planted there would run instead.
/// </summary>
static class Explorer
{
    static readonly string Exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    /// <summary>Shows the folder a file is in, with the file selected.</summary>
    public static void ShowFile(string path) => Start($"/select,\"{path}\"");

    public static void OpenFolder(string path) => Start($"\"{path}\"");

    static void Start(string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(Exe, arguments) { UseShellExecute = false });
    }
}
