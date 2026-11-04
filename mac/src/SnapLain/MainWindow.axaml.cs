using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SnapLain.Capture;
using SnapLain.Editor;
using SnapLain.Editor.Model;
using SnapLain.IO;
using SnapLain.Platform;
using SnapLain.Settings;
using SnapLain.Sharing;

namespace SnapLain;

/// <summary>One row of the capture history.</summary>
public sealed record CaptureItem(string Path, string Name, string Detail, Bitmap? Thumbnail);

public partial class MainWindow : Window
{
    const int DelaySeconds = 3;
    const int MaxHistory = 200;
    const int ThumbWidth = 208, ThumbHeight = 128; // 2× the list's 104×64 tile, for Retina screens

    // Thumbnails keyed by path and write time, so refreshing the list only decodes new files.
    readonly Dictionary<(string, DateTime), (Bitmap? Thumb, int Width, int Height)> _thumbs = new();
    readonly GlobalHotkey _hotkey = new();
    readonly AppTray _tray;
    bool _busy;
    int _refreshVersion;

    public MainWindow()
    {
        InitializeComponent();
        ShowFolder();
        CaptureLibrary.Changed += () => Dispatcher.UIThread.Post(ShowFolder);
        CaptureLibrary.Changed += () => _ = RefreshCapturesAsync();
        Activated += (_, _) => _ = RefreshCapturesAsync();
        _ = RefreshCapturesAsync();

        _tray = new AppTray(this);
        _hotkey.Pressed += OnHotkeyPressed;
        var configured = AppSettings.Current.CaptureHotkey;
        if (!configured.IsValid)
            AppSettings.Current.CaptureHotkey = configured = Hotkey.Default;
        if (_hotkey.Register(configured))
            ActiveHotkey = configured;
        ShowHotkey();
    }

    /// <summary>The capture shortcut currently registered with macOS; null if none could be.</summary>
    public Hotkey? ActiveHotkey { get; private set; }

    /// <summary>Quit has been confirmed; windows are closing for good.</summary>
    public bool IsExiting { get; private set; }

    /// <summary>Closing the window only hides it: SnapLain keeps running in the menu bar.</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (IsExiting)
            return;
        e.Cancel = true;
        Hide();
        if (!AppSettings.Current.TrayHintShown)
        {
            MacShell.Notify("SnapLain is still running",
                ActiveHotkey is Hotkey hotkey
                    ? $"Press {hotkey} to capture, or use the SnapLain icon in the menu bar."
                    : "Use the SnapLain icon in the menu bar to capture or quit.");
            AppSettings.Current.TrayHintShown = true;
            AppSettings.Current.Save();
        }
    }

    void OnHotkeyPressed()
    {
        if (SettingsPage.IsRecording && IsActive)
            SettingsPage.OnActiveHotkeyPressed();
        else
            CaptureRegion();
    }

    // ---- capture shortcut ----------------------------------------------------------------------

    /// <summary>
    /// Makes <paramref name="hotkey"/> the global capture shortcut. If macOS refuses it,
    /// returns false and the current shortcut stays active.
    /// </summary>
    public bool ChangeHotkey(Hotkey hotkey)
    {
        if (ActiveHotkey == hotkey)
            return true;
        bool changed = _hotkey.Register(hotkey);
        if (changed)
            ActiveHotkey = hotkey;
        else if (ActiveHotkey is Hotkey previous && !_hotkey.Register(previous))
            ActiveHotkey = null;
        ShowHotkey();
        return changed;
    }

    void ShowHotkey()
    {
        string? shortcut = ActiveHotkey?.ToString();
        HotkeyText.Text = shortcut is not null
            ? $"Press {shortcut} anywhere to capture"
            : CaptureService.IsSupported
                ? $"{AppSettings.Current.CaptureHotkey} couldn't be set up. Choose another in Settings"
                : "Capturing needs macOS. This build is running for UI work only";
        ToolTip.SetTip(CaptureCard, shortcut is not null
            ? $"Drag a region, or press Space and click a window ({shortcut})"
            : "Drag a region, or press Space and click a window");
        _tray.SetHotkey(shortcut);
    }

    // ---- window and menu bar -------------------------------------------------------------------

    /// <summary>Brings the window back from the menu bar (or from behind other windows).</summary>
    public void ShowFromTray(bool settings = false)
    {
        if (settings)
            SettingsTab.IsChecked = true;
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>Quits SnapLain: closes the editors (each keeps its capture), then the window and menu-bar icon.</summary>
    public async void ExitApplication()
    {
        foreach (var editor in Editors())
            if (!await editor.TryCloseAsync())
                return; // an editor with unsaved changes was kept open
        IsExiting = true;
        _hotkey.Dispose();
        _tray.Dispose();
        App.Desktop.Shutdown();
    }

    void Page_Changed(object? sender, RoutedEventArgs e)
    {
        if (CapturesPage is null || SettingsPage is null)
            return; // raised while the window is still being built
        bool settings = SettingsTab.IsChecked == true;
        SettingsPage.IsVisible = settings;
        CapturesPage.IsVisible = !settings;
        if (settings)
            SettingsPage.Refresh();
    }

    void ShowFolder()
    {
        FolderText.Text = CaptureLibrary.Folder;
        ToolTip.SetTip(FolderText, CaptureLibrary.Folder);
    }

    // ---- captures ------------------------------------------------------------------------------

    public void CaptureRegion() => _ = RunCapture(hide => CaptureService.CaptureInteractiveAsync(hide));

    public void CaptureFullscreen() => _ = RunCapture(hide => CaptureService.CaptureFullscreenAsync(hide));

    public void CaptureDelayed() => _ = RunCapture(hide => CaptureService.CaptureFullscreenAsync(hide, DelaySeconds * 1000));

    void Capture_Click(object? sender, RoutedEventArgs e) => CaptureRegion();

    void Fullscreen_Click(object? sender, RoutedEventArgs e) => CaptureFullscreen();

    void Delayed_Click(object? sender, RoutedEventArgs e) => CaptureDelayed();

    void Open_Click(object? sender, RoutedEventArgs e) => _ = EditorWindow.PickAndOpenAsync(this);

    /// <summary>
    /// Starting a capture saves the previous capture to the screenshot folder and hides its editor,
    /// so it stays out of the new shot. A successful capture replaces it; a cancelled one brings it back.
    /// </summary>
    async Task RunCapture(Func<Window?, Task<Bitmap?>> capture)
    {
        if (_busy)
            return;
        if (!CaptureService.IsSupported)
        {
            ShowFromTray();
            await MessageDialog.ShowAsync(this, "Capturing the screen needs macOS. On Windows, use the Windows version of SnapLain.");
            return;
        }
        if (!ScreenPermission.IsGranted && !ScreenPermission.Request())
        {
            ShowFromTray();
            if (await MessageDialog.ShowAsync(this,
                    "SnapLain needs permission to record the screen. Turn SnapLain on in System Settings › Privacy & Security › " +
                    "Screen & System Audio Recording, then quit and reopen SnapLain.",
                    "Open System Settings", "Not Now") == "Open System Settings")
                ScreenPermission.OpenSettings();
            return;
        }

        _busy = true;
        var previous = Editors().Where(w => w.IsCapture).ToList();
        foreach (var editor in previous)
        {
            editor.AutoSave();
            editor.Hide();
        }
        bool replaced = false;
        try
        {
            // The window is hidden for the shot only if it is showing; started from the menu bar it stays hidden.
            if (await capture(IsVisible ? this : null) is Bitmap image)
            {
                foreach (var editor in previous)
                    await editor.TryCloseAsync();
                replaced = true;
                var editorWindow = new EditorWindow(new SnapDocument(image), capturedAt: DateTime.Now);
                editorWindow.Show();
                editorWindow.Activate();
            }
        }
        finally
        {
            if (!replaced)
                foreach (var editor in previous)
                    editor.Show();
            _busy = false;
        }
    }

    static List<EditorWindow> Editors() => App.Desktop.Windows.OfType<EditorWindow>().ToList();

    // ---- capture history -------------------------------------------------------------------

    async Task RefreshCapturesAsync()
    {
        int version = Interlocked.Increment(ref _refreshVersion);
        var items = await Task.Run(() => CaptureLibrary.List(MaxHistory).Select(LoadItem).ToList());
        Dispatcher.UIThread.Post(() => ShowCaptures(items, version));
    }

    void ShowCaptures(List<CaptureItem> items, int version)
    {
        if (version != _refreshVersion)
            return; // a newer refresh superseded this one

        string? selected = (CaptureList.SelectedItem as CaptureItem)?.Path;
        CaptureList.ItemsSource = items;
        CaptureList.SelectedItem = items.FirstOrDefault(i => i.Path == selected);
        CountText.Text = items.Count.ToString();
        EmptyState.IsVisible = items.Count == 0;
    }

    CaptureItem LoadItem(CaptureEntry entry)
    {
        var file = new FileInfo(entry.Path);
        var key = (entry.Path, file.LastWriteTimeUtc);
        (Bitmap? Thumb, int Width, int Height) info;
        lock (_thumbs)
        {
            if (!_thumbs.TryGetValue(key, out info))
                _thumbs[key] = info = LoadThumbnail(entry.Path);
        }

        string size = info.Width > 0 ? $"{info.Width} × {info.Height}  ·  " : "";
        string detail = $"{FriendlyTime(entry.TakenAt)}  ·  {size}{FormatBytes(file.Exists ? file.Length : 0)}";
        return new CaptureItem(entry.Path, entry.Name, detail, info.Thumb);
    }

    /// <summary>Decodes a small copy of the image's top area, detached from the full-size bitmap.</summary>
    static (Bitmap?, int, int) LoadThumbnail(string path)
    {
        try
        {
            var size = Images.PngSize(path);
            using var stream = File.OpenRead(path);
            var scaled = Bitmap.DecodeToWidth(stream, Math.Min(ThumbWidth, size?.Width ?? ThumbWidth), BitmapInterpolationMode.HighQuality);
            // Tall captures would keep a long strip in memory; keep only what the tile shows.
            int rows = Math.Min(scaled.PixelSize.Height, ThumbHeight * 2);
            var thumb = rows < scaled.PixelSize.Height ? Images.Crop(scaled, new PixelRect(0, 0, scaled.PixelSize.Width, rows)) : scaled;
            return (thumb, size?.Width ?? 0, size?.Height ?? 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return (null, 0, 0);
        }
    }

    static string FriendlyTime(DateTime time)
    {
        string day = time.Date == DateTime.Today ? "Today"
            : time.Date == DateTime.Today.AddDays(-1) ? "Yesterday"
            : time.ToString("d MMM yyyy");
        return $"{day}, {time:T}";
    }

    static string FormatBytes(long bytes) =>
        bytes >= 1 << 20 ? $"{bytes / (double)(1 << 20):0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    void CaptureList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.DataContext is CaptureItem item)
            _ = EditorWindow.OpenFileAsync(item.Path, this);
    }

    void CaptureList_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && CaptureList.SelectedItem is CaptureItem item)
            _ = EditorWindow.OpenFileAsync(item.Path, this);
    }

    void EditItem_Click(object? sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is CaptureItem item)
            _ = EditorWindow.OpenFileAsync(item.Path, this);
    }

    async void CopyItem_Click(object? sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is CaptureItem item && !await ShareService.CopyImageAsync(item.Path))
            await MessageDialog.ShowAsync(this, $"Couldn't copy {item.Name}.");
    }

    void RevealItem_Click(object? sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is CaptureItem item)
            MacShell.Reveal(item.Path);
    }

    void OpenFolder_Click(object? sender, RoutedEventArgs e) => OpenCaptureFolder();

    public void OpenCaptureFolder()
    {
        try
        {
            Directory.CreateDirectory(CaptureLibrary.Folder);
            MacShell.Open(CaptureLibrary.Folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = MessageDialog.ShowAsync(this, $"Couldn't open {CaptureLibrary.Folder}:\n{ex.Message}");
        }
    }

    static CaptureItem? ItemOf(object? sender) => (sender as Control)?.DataContext as CaptureItem;
}
