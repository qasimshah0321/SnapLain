using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace SnapLain.Settings;

/// <summary>A newer SnapLain on GitHub: its version and the setup to download.</summary>
public sealed record UpdateInfo(Version Version, string DownloadUrl, string AssetName, string PageUrl);

/// <summary>
/// Looks for a newer release of SnapLain on GitHub and installs it: downloads the setup (or the zip holding it),
/// starts it and lets SnapLain close so it can be replaced. Only the public releases API is called; nothing about the
/// PC or the user is sent. Store and MSI installs are updated by their own installers instead.
/// </summary>
public static class UpdateService
{
    const string LatestRelease = "https://api.github.com/repos/qasimshah0321/SnapLain/releases/latest";
    static readonly TimeSpan CheckEvery = TimeSpan.FromHours(20);

    // Before the client: static fields are set up in this order, and the client's user agent names the version.
    public static Version Current { get; } = Normalize(Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0));

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"SnapLain-Updater/{Current.ToString(3)}"); // GitHub's API requires a user agent
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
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

    /// <summary>The newest release if it's newer than this SnapLain, else null. Throws on network or API errors.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken cancel = default)
    {
        using var response = await Http.GetAsync(LatestRelease, cancel);
        AppSettings.Current.LastUpdateCheck = DateTime.UtcNow;
        AppSettings.Current.Save();
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return SetAvailable(null); // nothing released yet
        response.EnsureSuccessStatusCode();

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
        var root = json.RootElement;
        if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean()
            || root.TryGetProperty("prerelease", out var pre) && pre.GetBoolean())
            return SetAvailable(null);
        if (ParseVersion(root.GetProperty("tag_name").GetString()) is not Version latest || latest <= Current)
            return SetAvailable(null);

        // The Windows setup: an .exe, or the zip it's shipped in; the macOS .dmg and other files are left alone.
        var asset = root.GetProperty("assets").EnumerateArray()
            .Select(a => (Name: a.GetProperty("name").GetString() ?? "", Url: a.GetProperty("browser_download_url").GetString() ?? ""))
            .Where(a => a.Name.Contains("Setup", StringComparison.OrdinalIgnoreCase)
                        && (a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .FirstOrDefault();
        if (asset.Url.Length == 0)
            return SetAvailable(null);
        string page = root.TryGetProperty("html_url", out var html) ? html.GetString() ?? "" : "";
        return SetAvailable(new UpdateInfo(latest, asset.Url, asset.Name, page));
    }

    static UpdateInfo? SetAvailable(UpdateInfo? update)
    {
        Available = update;
        AvailableChanged?.Invoke();
        return update;
    }

    /// <summary>
    /// Downloads the setup and starts it. The caller then exits SnapLain; the setup waits for it to close, replaces it
    /// and offers to start the new version.
    /// </summary>
    public static async Task DownloadAndStartAsync(UpdateInfo update, IProgress<double>? progress, CancellationToken cancel = default)
    {
        string folder = Path.Combine(Path.GetTempPath(), "SnapLain-Update", update.Version.ToString());
        Directory.CreateDirectory(folder);
        string download = Path.Combine(folder, Path.GetFileName(update.AssetName));

        using (var response = await Http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancel))
        {
            response.EnsureSuccessStatusCode();
            long? total = response.Content.Headers.ContentLength;
            await using var source = await response.Content.ReadAsStreamAsync(cancel);
            await using var target = File.Create(download);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancel)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancel);
                done += read;
                if (total > 0)
                    progress?.Report((double)done / total.Value);
            }
        }

        string setup = download;
        if (download.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            string extracted = Path.Combine(folder, "setup");
            if (Directory.Exists(extracted))
                Directory.Delete(extracted, recursive: true);
            ZipFile.ExtractToDirectory(download, extracted);
            setup = Directory.EnumerateFiles(extracted, "*.exe", SearchOption.AllDirectories)
                .FirstOrDefault(f => Path.GetFileName(f).Contains("Setup", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException("The downloaded update has no setup program in it.");
        }
        Process.Start(new ProcessStartInfo(setup) { UseShellExecute = true });
    }

    /// <summary>"v1.2.0", "1.2" or "SnapLain-1.2.0" as a version; null if there's no version in it.</summary>
    static Version? ParseVersion(string? tag)
    {
        if (tag is null)
            return null;
        var digits = new string(tag.SkipWhile(c => !char.IsDigit(c)).TakeWhile(c => char.IsDigit(c) || c == '.').ToArray()).Trim('.');
        return Version.TryParse(digits.Contains('.') ? digits : digits + ".0", out var version) ? Normalize(version) : null;
    }

    /// <summary>Unset parts count as 0, so 1.2 and 1.2.0.0 compare equal.</summary>
    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
}
