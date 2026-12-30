using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace SnapLain.Settings;

/// <summary>A newer SnapLain: its version, and the setup's name, exact size and SHA-256, all from the signed update.json.</summary>
public sealed record UpdateInfo(Version Version, string FileName, long Size, string Sha256);

/// <summary>
/// Looks for a newer SnapLain in the public Setups repository and installs it. update.json there is signed with a key
/// kept off GitHub (tools/UpdateSigner), so someone who gets into the repository still can't make SnapLain run
/// their program: the signature is checked first, then the setup's size and hash, and only then is it started.
/// Nothing about the PC or the user is sent. Store and MSI installs are updated by their own installers instead.
/// </summary>
public static class UpdateService
{
    const string Feed = "https://raw.githubusercontent.com/qasimshah0321/Setups/main/SnapLain/";
    const long LargestSetup = 500L << 20;

    /// <summary>The public half of the update signing key (ECDSA P-256).</summary>
    const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEeukTZ3ByOvKhtGBzs5OS89IoC/ggyqS4uMsuQEO9krbfWUS1R0VRcGejPhXBqzZislG7MrLP3Ds63qxOGSW8YQ==";

    static readonly TimeSpan CheckEvery = TimeSpan.FromHours(20);

    // Before the client: static fields are set up in this order, and the client's user agent names the version.
    public static Version Current { get; } = Normalize(Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0));

    /// <summary>The running version as shown in the app, such as "0.16.2".</summary>
    public static string CurrentText { get; } = Current.ToString(3);

    internal static HttpClient Http { get; set; } = CreateClient();

    static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"SnapLain-Updater/{Current.ToString(3)}");
        return client;
    }

    /// <summary>
    /// installer\build-msi.ps1 puts this file next to SnapLain.exe. An MSI install is updated with a newer MSI; the
    /// GitHub setup would add a second, separate copy, so the update check is off for it.
    /// </summary>
    public const string MsiMarkerFile = "InstalledByMsi.txt";

    /// <summary>Installed from the SnapLain MSI.</summary>
    public static bool IsMsiInstall { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, MsiMarkerFile));

    /// <summary>False for the Microsoft Store package and the MSI, which are updated by their own installers.</summary>
    public static bool CanUpdate => !StartupRegistration.IsPackaged && !IsMsiInstall;

    /// <summary>The update found by the last check, if any; shown in Settings.</summary>
    public static UpdateInfo? Available { get; private set; }

    public static event Action? AvailableChanged;

    /// <summary>Whether the automatic daily check is due.</summary>
    public static bool IsCheckDue =>
        CanUpdate && AppSettings.Current.CheckForUpdates
        && (AppSettings.Current.LastUpdateCheck is not DateTime last || DateTime.UtcNow - last > CheckEvery);

    /// <summary>
    /// The newest version if it's newer than this SnapLain, else null. Throws HttpRequestException when it can't be
    /// looked up, and InvalidDataException when the answer isn't signed by SnapLain's key.
    /// </summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken cancel = default)
    {
        using var response = await Http.GetAsync(Feed + "update.json", cancel);
        response.EnsureSuccessStatusCode();
        var latest = ReadSigned(await response.Content.ReadAsStringAsync(cancel));
        AppSettings.Current.LastUpdateCheck = DateTime.UtcNow;
        AppSettings.Current.Save();
        return SetAvailable(latest.Version > Current ? latest : null);
    }

    /// <summary>What update.json says, once its signature has been checked. Throws InvalidDataException otherwise.</summary>
    internal static UpdateInfo ReadSigned(string json)
    {
        try
        {
            using var envelope = JsonDocument.Parse(json);
            byte[] payload = envelope.RootElement.GetProperty("payload").GetBytesFromBase64();
            byte[] signature = envelope.RootElement.GetProperty("signature").GetBytesFromBase64();
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PublicKey), out _);
            if (!key.VerifyData(payload, signature, HashAlgorithmName.SHA256))
                throw new InvalidDataException("The update isn't signed by SnapLain.");

            using var signed = JsonDocument.Parse(payload);
            var root = signed.RootElement;
            string file = root.GetProperty("file").GetString() ?? "", hash = root.GetProperty("sha256").GetString() ?? "";
            long size = root.GetProperty("size").GetInt64();
            if (root.GetProperty("product").GetString() != "SnapLain"
                || !Version.TryParse(root.GetProperty("version").GetString(), out var version)
                || !System.Text.RegularExpressions.Regex.IsMatch(file, @"\ASnapLain-Setup-[0-9.]+\.exe\z")
                || hash.Length != 64 || size is <= 0 or > LargestSetup)
                throw new InvalidDataException("The update's details aren't valid.");
            return new UpdateInfo(Normalize(version), file, size, hash);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or CryptographicException)
        {
            throw new InvalidDataException("The update information is damaged.", ex);
        }
    }

    static UpdateInfo? SetAvailable(UpdateInfo? update)
    {
        Available = update;
        AvailableChanged?.Invoke();
        return update;
    }

    /// <summary>
    /// Downloads the setup, checks it and starts it. The caller then exits SnapLain; the setup waits for it to close,
    /// replaces it and offers to start the new version.
    /// </summary>
    public static async Task DownloadAndStartAsync(UpdateInfo update, IProgress<double>? progress, CancellationToken cancel = default)
    {
        string setup = await DownloadAsync(update, progress, cancel);
        // Held open without sharing writes or deletes, so the file that was checked is the file that starts.
        using var held = new FileStream(setup, FileMode.Open, FileAccess.Read, FileShare.Read);
        await CheckFileAsync(held, update, cancel);
        Process.Start(new ProcessStartInfo(setup) { UseShellExecute = true });
    }

    static string DownloadFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SnapLain", "Updates");

    /// <summary>Downloads the setup into a new folder of its own, stopping if it's bigger than it should be.</summary>
    internal static async Task<string> DownloadAsync(UpdateInfo update, IProgress<double>? progress, CancellationToken cancel = default)
    {
        DeleteOldDownloads();
        string folder = Path.Combine(DownloadFolder, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string setup = Path.Combine(folder, update.FileName);
        using var response = await Http.GetAsync(Feed + update.FileName, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(cancel);
        await using var target = new FileStream(setup, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[81920];
        long done = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancel)) > 0)
        {
            done += read;
            if (done > update.Size)
                throw new InvalidDataException("The download is bigger than it should be, so it wasn't installed.");
            await target.WriteAsync(buffer.AsMemory(0, read), cancel);
            progress?.Report((double)done / update.Size);
        }
        return setup;
    }

    /// <summary>Throws InvalidDataException unless the file is exactly the one update.json was signed for.</summary>
    internal static async Task CheckFileAsync(Stream file, UpdateInfo update, CancellationToken cancel = default)
    {
        string hash = Convert.ToHexString(await SHA256.HashDataAsync(file, cancel));
        if (file.Length != update.Size || !hash.Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The download doesn't match the signed update, so it wasn't installed.");
    }

    static void DeleteOldDownloads()
    {
        try
        {
            if (Directory.Exists(DownloadFolder))
                Directory.Delete(DownloadFolder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A setup from there is still running; the next update clears it.
        }
    }

    /// <summary>Unset parts count as 0, so 1.2 and 1.2.0.0 compare equal.</summary>
    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
}
