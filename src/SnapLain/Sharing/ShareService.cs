using System.Diagnostics;
using System.IO;
using System.Printing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SnapLain.IO;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Streams;
using static SnapLain.Native.NativeMethods;
using Clipboard = System.Windows.Clipboard;
using Image = System.Windows.Controls.Image;
using Rect = System.Windows.Rect;
using Size = System.Windows.Size;

namespace SnapLain.Sharing;

public enum EmailResult { Opened, Cancelled, NoMailProgram, Failed }

/// <summary>Sends a flattened capture to a printer, an email, WhatsApp or the Windows share panel.</summary>
public static class ShareService
{
    const double PrintMargin = 48; // half an inch, in DIPs

    // ---- print ---------------------------------------------------------------------------------

    /// <summary>
    /// Shows the print dialog and prints the image, centred and scaled down to the page width.
    /// Long captures (scrolling) continue over as many pages as they need; others fit one page.
    /// Returns false if the user cancelled.
    /// </summary>
    public static bool Print(BitmapSource image, string title)
    {
        var dialog = new PrintDialog { UserPageRangeEnabled = false };
        dialog.PrintTicket.PageOrientation = image.PixelWidth > image.PixelHeight ? PageOrientation.Landscape : PageOrientation.Portrait;
        if (dialog.ShowDialog() != true)
            return false;
        var document = BuildPrintDocument(image, new Size(dialog.PrintableAreaWidth, dialog.PrintableAreaHeight));
        dialog.PrintDocument(document.DocumentPaginator, title);
        return true;
    }

    /// <summary>Lays the image out on pages of <paramref name="page"/> size (in DIPs) with half-inch margins.</summary>
    public static FixedDocument BuildPrintDocument(BitmapSource image, Size page)
    {
        double width = page.Width - 2 * PrintMargin, height = page.Height - 2 * PrintMargin;
        double fitWidth = Math.Min(1, width / image.PixelWidth); // 1 image pixel = 1/96 inch at most
        double fitPage = Math.Min(fitWidth, height / image.PixelHeight);
        // Shrinking a long capture to one page makes it unreadable; past twice the page's height, use more pages.
        double scale = image.PixelHeight * fitWidth > 2 * height ? fitWidth : fitPage;

        int sliceRows = Math.Max(1, (int)(height / scale));
        var document = new FixedDocument();
        document.DocumentPaginator.PageSize = page;
        for (int y = 0; y < image.PixelHeight; y += sliceRows)
        {
            var slice = new CroppedBitmap(image, new Int32Rect(0, y, image.PixelWidth, Math.Min(sliceRows, image.PixelHeight - y)));
            slice.Freeze();
            var picture = new Image { Source = slice, Stretch = Stretch.Fill, Width = slice.PixelWidth * scale, Height = slice.PixelHeight * scale };
            RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
            FixedPage.SetLeft(picture, PrintMargin + (width - picture.Width) / 2);
            FixedPage.SetTop(picture, PrintMargin);

            var fixedPage = new FixedPage { Width = page.Width, Height = page.Height };
            fixedPage.Children.Add(picture);
            fixedPage.Measure(page);
            fixedPage.Arrange(new Rect(page));
            var content = new PageContent();
            ((IAddChild)content).AddChild(fixedPage);
            document.Pages.Add(content);
        }
        return document;
    }

    // ---- files for other apps ------------------------------------------------------------------

    static readonly string ShareFolder = Path.Combine(Path.GetTempPath(), "SnapLain", "Share");

    /// <summary>
    /// Deletes shared pictures more than a day old, so private captures don't stay in the temporary folder. Runs when
    /// SnapLain starts, every few hours after that, and with each share.
    /// </summary>
    public static void DeleteOldTempFiles()
    {
        try
        {
            if (!Directory.Exists(ShareFolder))
                return;
            foreach (var old in new DirectoryInfo(ShareFolder).EnumerateFiles().Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)))
            {
                try { old.Delete(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // still attached to an open email; try again next time
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Writes the image to a temporary PNG named after the capture, for apps that take a file.</summary>
    public static string WriteTempFile(BitmapSource image, string name)
    {
        string folder = ShareFolder;
        Directory.CreateDirectory(folder);
        DeleteOldTempFiles();

        string stem = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c));
        for (int n = 1; ; n++)
        {
            string path = Path.Combine(folder, n == 1 ? $"{stem}.png" : $"{stem}_{n}.png");
            try
            {
                ProjectFile.Export(path, image);
                return path;
            }
            catch (IOException) when (n < 20)
            {
                // An earlier copy is still open in a mail or chat app; use another name.
            }
        }
    }

    // ---- email ---------------------------------------------------------------------------------

    /// <summary>
    /// Opens a new message in the default mail program (Outlook, Thunderbird…) with the file attached,
    /// through Simple MAPI. Mail apps without MAPI support (Windows Mail, new Outlook) report NoMailProgram.
    /// </summary>
    public static Task<EmailResult> EmailAsync(string file, string subject)
    {
        if (!HasMapiMailProgram())
            return Task.FromResult(EmailResult.NoMailProgram);

        // MAPISendMail blocks until the compose window closes in many clients, so it gets its own STA thread.
        var result = new TaskCompletionSource<EmailResult>();
        var thread = new Thread(() =>
        {
            try
            {
                result.SetResult(SendMail(file, subject) switch
                {
                    SUCCESS_SUCCESS => EmailResult.Opened,
                    MAPI_USER_ABORT => EmailResult.Cancelled,
                    _ => EmailResult.Failed,
                });
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or SEHException)
            {
                result.SetResult(EmailResult.Failed);
            }
        }) { IsBackground = true, Name = "SnapLain email" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    static uint SendMail(string file, string subject)
    {
        var attachment = new MapiFileDescW { Position = 0xFFFFFFFF, PathName = file, FileName = Path.GetFileName(file) };
        IntPtr files = Marshal.AllocHGlobal(Marshal.SizeOf<MapiFileDescW>());
        try
        {
            Marshal.StructureToPtr(attachment, files, fDeleteOld: false);
            var message = new MapiMessageW { Subject = subject, NoteText = "", FileCount = 1, Files = files };
            return MAPISendMailW(IntPtr.Zero, IntPtr.Zero, ref message, MAPI_DIALOG | MAPI_LOGON_UI, 0);
        }
        finally
        {
            Marshal.DestroyStructure<MapiFileDescW>(files);
            Marshal.FreeHGlobal(files);
        }
    }

    /// <summary>A mail program is registered as the Simple MAPI handler (per user, else machine-wide).</summary>
    static bool HasMapiMailProgram()
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = root.OpenSubKey(@"Software\Clients\Mail");
            if (key?.GetValue(null) is string { Length: > 0 })
                return true;
        }
        return false;
    }

    // ---- WhatsApp ------------------------------------------------------------------------------

    public static bool IsWhatsAppInstalled => HasProtocolHandler("whatsapp");

    /// <summary>
    /// WhatsApp has no way to receive a file from another app except the Windows share panel, so the
    /// image goes on the clipboard and WhatsApp Desktop (or WhatsApp Web) opens for the user to paste it.
    /// Returns true if the desktop app was opened.
    /// </summary>
    public static bool OpenWhatsAppWithImage(BitmapSource image)
    {
        CopyImage(image);
        bool desktop = IsWhatsAppInstalled;
        Process.Start(new ProcessStartInfo(desktop ? "whatsapp:" : "https://web.whatsapp.com/") { UseShellExecute = true });
        return desktop;
    }

    /// <summary>Puts the image on the clipboard as opaque pixels (many apps paste premultiplied alpha as black).</summary>
    public static void CopyImage(BitmapSource image)
    {
        var opaque = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
        opaque.Freeze();
        Clipboard.SetImage(opaque);
    }

    static bool HasProtocolHandler(string scheme)
    {
        uint length = 0;
        return AssocQueryString(ASSOCF_IS_PROTOCOL, ASSOCSTR_FRIENDLYAPPNAME, scheme, null, null, ref length) is 0 or 1 && length > 1;
    }

    // ---- Windows share panel -------------------------------------------------------------------

    /// <summary>Opens the Windows share panel (Mail, Outlook, WhatsApp, Nearby sharing…) for the file.</summary>
    public static void ShowSharePanel(Window owner, string file, string title)
    {
        IntPtr hwnd = new WindowInteropHelper(owner).Handle;
        var manager = DataTransferManagerInterop.GetForWindow(hwnd);
        TypedEventHandler<DataTransferManager, DataRequestedEventArgs>? handler = null;
        handler = async (sender, args) =>
        {
            sender.DataRequested -= handler; // one request per Share click
            var request = args.Request;
            var deferral = request.GetDeferral();
            try
            {
                request.Data.Properties.Title = title;
                var storageFile = await StorageFile.GetFileFromPathAsync(file);
                request.Data.SetStorageItems(new IStorageItem[] { storageFile });
                request.Data.SetBitmap(RandomAccessStreamReference.CreateFromFile(storageFile));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
            {
                request.FailWithDisplayText($"SnapLain couldn't share the image: {ex.Message}");
            }
            finally
            {
                deferral.Complete();
            }
        };
        manager.DataRequested += handler;
        DataTransferManagerInterop.ShowShareUIForWindow(hwnd);
    }
}
