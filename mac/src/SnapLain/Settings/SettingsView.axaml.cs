using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SnapLain.IO;
using SnapLain.Platform;

namespace SnapLain.Settings;

/// <summary>The Settings page of the main window: capture shortcut, screenshot folder, permission and login start.</summary>
public partial class SettingsView : UserControl
{
    const string RecordingPrompt = "Press the new shortcut…";

    bool _showingLogin;

    public SettingsView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => Refresh();
        CaptureLibrary.Changed += () => Dispatcher.UIThread.Post(ShowFolder);
        ShortcutBox.GotFocus += (_, _) => StartRecording();
        ShortcutBox.LostFocus += (_, _) =>
        {
            IsRecording = false;
            ShowShortcut();
        };
        ShortcutBox.AddHandler(KeyDownEvent, ShortcutBox_KeyDown, RoutingStrategies.Tunnel);
        ShortcutBox.AddHandler(KeyUpEvent, ShortcutBox_KeyUp, RoutingStrategies.Tunnel);
    }

    /// <summary>True while the shortcut box is waiting for a key combination.</summary>
    public bool IsRecording { get; private set; }

    MainWindow? Host => TopLevel.GetTopLevel(this) as MainWindow;

    public void Refresh()
    {
        ShowShortcut();
        ShowFolder();
        ShowPermission();
        ShowLogin();
        var configured = AppSettings.Current.CaptureHotkey;
        if (Host is { ActiveHotkey: var active } && active != configured && OperatingSystem.IsMacOS())
            SetStatus(ShortcutStatus, $"{configured} couldn't be set up, so it isn't active. Choose a different shortcut.", warning: true);
    }

    // ---- capture shortcut --------------------------------------------------------------------

    void ShowShortcut() => ShortcutBox.Text = IsRecording ? RecordingPrompt : AppSettings.Current.CaptureHotkey.ToString();

    void StartRecording()
    {
        IsRecording = true;
        ShowShortcut();
        SetStatus(ShortcutStatus, "Press the keys together, for example ⌃⇧S or ⌥⌘2. Esc cancels.", warning: false);
    }

    void ShortcutBox_KeyDown(object? sender, KeyEventArgs e)
    {
        var modifiers = e.KeyModifiers;
        if (e.Key == Key.Tab && modifiers is KeyModifiers.None or KeyModifiers.Shift)
            return; // keep keyboard navigation working
        e.Handled = true;

        if (e.Key == Key.Escape && modifiers == KeyModifiers.None)
        {
            ShortcutStatus.IsVisible = false;
            StopRecording();
        }
        else if (Hotkey.IsModifierKey(e.Key))
            ShortcutBox.Text = Hotkey.Partial(modifiers);
        else if (e.Key != Key.None)
            Apply(new Hotkey(modifiers, e.Key));
    }

    void ShortcutBox_KeyUp(object? sender, KeyEventArgs e)
    {
        if (Hotkey.IsModifierKey(e.Key) && IsRecording)
            ShortcutBox.Text = e.KeyModifiers == KeyModifiers.None ? RecordingPrompt : Hotkey.Partial(e.KeyModifiers);
    }

    /// <summary>The active shortcut never reaches the box (macOS delivers it as a hotkey), so the window forwards it.</summary>
    public void OnActiveHotkeyPressed()
    {
        StopRecording();
        SetStatus(ShortcutStatus, $"{AppSettings.Current.CaptureHotkey} is already your shortcut.", warning: false);
    }

    void ResetShortcut_Click(object? sender, RoutedEventArgs e) => Apply(Hotkey.Default);

    void Apply(Hotkey hotkey)
    {
        if (!hotkey.IsValid)
        {
            ShortcutBox.Text = RecordingPrompt;
            SetStatus(ShortcutStatus, "Add ⌃, ⌥, ⇧ or ⌘ to that key. Only F1–F20 work on their own.", warning: true);
            return;
        }
        if (Host?.ChangeHotkey(hotkey) != true)
        {
            if (IsRecording)
                ShortcutBox.Text = RecordingPrompt;
            SetStatus(ShortcutStatus, OperatingSystem.IsMacOS()
                ? $"{hotkey} is already used by another app. Try a different combination."
                : "Shortcuts can only be set on macOS.", warning: true);
            return;
        }

        AppSettings.Current.CaptureHotkey = hotkey;
        bool saved = AppSettings.Current.Save();
        StopRecording();
        ShowShortcut();
        SetStatus(ShortcutStatus, saved
            ? $"Saved. Press {hotkey} anywhere to capture."
            : $"{hotkey} works now, but the setting couldn't be saved for next time.", warning: !saved);
    }

    void StopRecording()
    {
        if (ShortcutBox.IsFocused)
            TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
        IsRecording = false;
        ShowShortcut();
    }

    // ---- screenshot folder -------------------------------------------------------------------

    void ShowFolder()
    {
        FolderBox.Text = CaptureLibrary.Folder;
        ToolTip.SetTip(FolderBox, CaptureLibrary.Folder);
        DefaultFolderButton.IsEnabled = !CaptureLibrary.IsDefaultFolder;
        ToolTip.SetTip(DefaultFolderButton, CaptureLibrary.DefaultFolder);
    }

    async void ChangeFolder_Click(object? sender, RoutedEventArgs e)
    {
        var storage = TopLevel.GetTopLevel(this)!.StorageProvider;
        var options = new FolderPickerOpenOptions { Title = "Choose where SnapLain saves captures" };
        if (Directory.Exists(CaptureLibrary.Folder))
            options.SuggestedStartLocation = await storage.TryGetFolderFromPathAsync(CaptureLibrary.Folder);
        var folders = await storage.OpenFolderPickerAsync(options);
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is string path)
            await ChangeFolderAsync(path);
    }

    void DefaultFolder_Click(object? sender, RoutedEventArgs e) => _ = ChangeFolderAsync(null);

    async Task ChangeFolderAsync(string? folder)
    {
        string previous = CaptureLibrary.Folder;
        try
        {
            CaptureLibrary.SetFolder(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            SetStatus(FolderStatus, $"SnapLain can't save to that folder: {ex.Message}", warning: true);
            return;
        }
        if (string.Equals(Path.GetFullPath(previous), Path.GetFullPath(CaptureLibrary.Folder), StringComparison.Ordinal))
        {
            FolderStatus.IsVisible = false;
            return;
        }

        int count = CaptureLibrary.List(int.MaxValue, previous).Count;
        string message = "New captures will be saved here.";
        if (count > 0 && Host is MainWindow host && await MessageDialog.ShowAsync(host,
                $"Move your {count} existing capture{(count == 1 ? "" : "s")} from\n{previous}\nto the new folder too?",
                "Move", "Leave Them") == "Move")
        {
            var (moved, failed) = CaptureLibrary.MoveCaptures(previous, CaptureLibrary.Folder);
            message += failed == 0 ? $" Moved {moved} capture{(moved == 1 ? "" : "s")}."
                : $" Moved {moved}; {failed} couldn't be moved and stay in the old folder.";
        }
        else if (count > 0)
            message += " Earlier captures stay in the previous folder.";
        SetStatus(FolderStatus, message, warning: false);
    }

    // ---- screen recording permission ---------------------------------------------------------

    void ShowPermission()
    {
        bool granted = ScreenPermission.IsGranted;
        PermissionText.Text = granted
            ? "Allowed. SnapLain can capture other apps' windows."
            : "Not allowed yet. Without it, captures show only the desktop. Turn SnapLain on in Privacy & Security › Screen & System Audio Recording, then reopen SnapLain.";
        PermissionText.Foreground = (IBrush)this.FindResource(granted ? "MutedBrush" : "SparkBrush")!;
        PermissionButton.IsVisible = !granted;
    }

    void Permission_Click(object? sender, RoutedEventArgs e)
    {
        ScreenPermission.Request();
        ScreenPermission.OpenSettings();
    }

    // ---- open at login -----------------------------------------------------------------------

    void ShowLogin()
    {
        _showingLogin = true;
        LoginToggle.IsChecked = LoginItem.IsEnabled;
        LoginToggle.IsEnabled = LoginItem.IsSupported;
        _showingLogin = false;
    }

    void Login_Changed(object? sender, RoutedEventArgs e)
    {
        if (_showingLogin)
            return;
        bool enable = LoginToggle.IsChecked == true;
        try
        {
            LoginItem.SetEnabled(enable);
            SetStatus(LoginStatus, enable
                ? "SnapLain will start in the menu bar the next time you log in."
                : "SnapLain won't start when you log in.", warning: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            SetStatus(LoginStatus, $"macOS didn't allow the change: {ex.Message}", warning: true);
        }
        ShowLogin();
    }

    void SetStatus(TextBlock target, string text, bool warning)
    {
        target.Text = text;
        target.Foreground = (IBrush)this.FindResource(warning ? "SparkBrush" : "SkyBrush")!;
        target.IsVisible = true;
    }
}
