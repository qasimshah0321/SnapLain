using Avalonia.Media.Imaging;
using SnapLain.IO;
using SnapLain.Platform;

namespace SnapLain.Sharing;

public enum ShareResult { Done, Fallback, Failed }

/// <summary>Sends a flattened capture to Preview (for printing), Mail, WhatsApp or the clipboard.</summary>
public static class ShareService
{
    const string WhatsAppBundleId = "net.whatsapp.WhatsApp";

    /// <summary>Writes the image to a temporary PNG named after the capture, for apps that take a file.</summary>
    public static string WriteTempFile(Bitmap image, string name)
    {
        string folder = Path.Combine(Path.GetTempPath(), "SnapLain", "Share");
        Directory.CreateDirectory(folder);
        foreach (var old in new DirectoryInfo(folder).EnumerateFiles().Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)))
        {
            try { old.Delete(); }
            catch (IOException) { } // still attached to an open email; try again next time
        }

        string stem = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ':' ? '-' : c));
        for (int n = 1; ; n++)
        {
            string path = Path.Combine(folder, n == 1 ? $"{stem}.png" : $"{stem}_{n}.png");
            if (File.Exists(path) && n < 20)
                continue;
            ProjectFile.Export(path, image);
            return path;
        }
    }

    /// <summary>Opens the image in Preview, whose File › Print handles paper size, scaling and long captures.</summary>
    public static Task<bool> OpenForPrintingAsync(string file) => MacShell.OpenWithAsync("Preview", file);

    /// <summary>
    /// A new Apple Mail message with the image attached. If Mail can't be used (another mail app, or
    /// permission refused), opens a blank message in the default mail app and shows the file in Finder
    /// to drag in, and returns Fallback.
    /// </summary>
    public static async Task<ShareResult> EmailAsync(string file, string subject)
    {
        if (await MacShell.MailWithAttachmentAsync(subject, file))
            return ShareResult.Done;
        MacShell.Open($"mailto:?subject={Uri.EscapeDataString(subject)}");
        MacShell.Reveal(file);
        return ShareResult.Fallback;
    }

    /// <summary>
    /// WhatsApp can't receive a file from another app directly, so the image goes on the clipboard and
    /// WhatsApp (or WhatsApp Web) opens for the user to paste it. Returns Done for the app, Fallback for the
    /// web, Failed if the image couldn't be copied.
    /// </summary>
    public static async Task<ShareResult> OpenWhatsAppWithImageAsync(string file)
    {
        if (!await CopyImageAsync(file))
            return ShareResult.Failed;
        if (await MacShell.OpenAppAsync(WhatsAppBundleId))
            return ShareResult.Done;
        MacShell.Open("https://web.whatsapp.com/");
        return ShareResult.Fallback;
    }

    /// <summary>Puts a PNG file on the clipboard as an image.</summary>
    public static Task<bool> CopyImageAsync(string file) => MacShell.CopyPngAsync(file);
}
