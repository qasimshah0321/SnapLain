using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Pixora.IO;

namespace Pixora.Settings;

/// <summary>The Settings page of the main window: capture shortcut and screenshot folder.</summary>
public partial class SettingsView : UserControl
{
    const string RecordingPrompt = "Press the new shortcut…";

    public SettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();
        CaptureLibrary.Changed += () => Dispatcher.Invoke(ShowFolder);
    }

    /// <summary>True while the shortcut box is waiting for a key combination.</summary>
    public bool IsRecording { get; private set; }

    MainWindow? Host => Window.GetWindow(this) as MainWindow;

    public void Refresh()
    {
        ShowShortcut();
        ShowFolder();
        ShowStartup();
        var configured = AppSettings.Current.CaptureHotkey;
        if (Host is { ActiveHotkey: var active } && active != configured)
            SetStatus(ShortcutStatus, $"{configured} is used by another app, so it isn't active. Choose a different shortcut.", warning: true);
    }

    // ---- capture shortcut --------------------------------------------------------------------

    void ShowShortcut()
    {
        var hotkey = AppSettings.Current.CaptureHotkey;
        ShortcutBox.Text = IsRecording ? RecordingPrompt : hotkey.ToString();
        PrintScreenHint.Visibility = hotkey.Key == Key.Snapshot ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShortcutBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        IsRecording = true;
        ShowShortcut();
        SetStatus(ShortcutStatus, "Press the keys together, for example Ctrl+Shift+S. Esc cancels.", warning: false);
    }

    void ShortcutBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        IsRecording = false;
        ShowShortcut();
    }

    void ShortcutBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        if (key == Key.Tab && modifiers is ModifierKeys.None or ModifierKeys.Shift)
            return; // keep keyboard navigation working
        e.Handled = true;

        if (key == Key.Escape && modifiers == ModifierKeys.None)
        {
            ShortcutStatus.Visibility = Visibility.Collapsed;
            StopRecording();
        }
        else if (Hotkey.IsModifierKey(key))
            ShortcutBox.Text = Hotkey.Partial(modifiers);
        else if (key is not (Key.Snapshot or Key.ImeProcessed or Key.DeadCharProcessed))
            Apply(new Hotkey(modifiers, key)); // Print Screen only arrives as a key-up
    }

    void ShortcutBox_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Snapshot)
        {
            e.Handled = true;
            Apply(new Hotkey(Keyboard.Modifiers, key));
        }
        else if (Hotkey.IsModifierKey(key) && IsRecording)
            ShortcutBox.Text = Keyboard.Modifiers == ModifierKeys.None ? RecordingPrompt : Hotkey.Partial(Keyboard.Modifiers);
    }

    /// <summary>The active shortcut never reaches the box (Windows delivers it as a hotkey), so the window forwards it.</summary>
    public void OnActiveHotkeyPressed()
    {
        StopRecording();
        SetStatus(ShortcutStatus, $"{AppSettings.Current.CaptureHotkey} is already your shortcut.", warning: false);
    }

    void ResetShortcut_Click(object sender, RoutedEventArgs e) => Apply(Hotkey.Default);

    void Apply(Hotkey hotkey)
    {
        if (!hotkey.IsValid)
        {
            ShortcutBox.Text = RecordingPrompt;
            SetStatus(ShortcutStatus, "Add Ctrl, Alt, Shift or Win to that key. Only F1–F24, Print Screen, Pause and Scroll Lock work on their own.", warning: true);
            return;
        }
        if (Host?.ChangeHotkey(hotkey) != true)
        {
            if (IsRecording)
                ShortcutBox.Text = RecordingPrompt;
            SetStatus(ShortcutStatus, $"{hotkey} is already used by another app. Try a different combination.", warning: true);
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
        if (ShortcutBox.IsKeyboardFocused)
            Keyboard.ClearFocus();
        IsRecording = false;
        ShowShortcut();
    }

    // ---- screenshot folder -------------------------------------------------------------------

    void ShowFolder()
    {
        FolderBox.Text = CaptureLibrary.Folder;
        FolderBox.ToolTip = CaptureLibrary.Folder;
        DefaultFolderButton.IsEnabled = !CaptureLibrary.IsDefaultFolder;
        DefaultFolderButton.ToolTip = CaptureLibrary.DefaultFolder;
    }

    void ChangeFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose where Pixora saves captures" };
        if (Directory.Exists(CaptureLibrary.Folder))
            dialog.InitialDirectory = CaptureLibrary.Folder;
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            ChangeFolder(dialog.FolderName);
    }

    void DefaultFolder_Click(object sender, RoutedEventArgs e) => ChangeFolder(null);

    void ChangeFolder(string? folder)
    {
        string previous = CaptureLibrary.Folder;
        try
        {
            CaptureLibrary.SetFolder(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            SetStatus(FolderStatus, $"Pixora can't save to that folder: {ex.Message}", warning: true);
            return;
        }
        if (string.Equals(Path.GetFullPath(previous), Path.GetFullPath(CaptureLibrary.Folder), StringComparison.OrdinalIgnoreCase))
        {
            FolderStatus.Visibility = Visibility.Collapsed;
            return;
        }

        int count = CaptureLibrary.List(int.MaxValue, previous).Count;
        string message = "New captures will be saved here.";
        if (count > 0 && MessageBox.Show(Window.GetWindow(this),
                $"Move your {count} existing capture{(count == 1 ? "" : "s")} from\n{previous}\nto the new folder too?",
                "Pixora", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            var (moved, failed) = CaptureLibrary.MoveCaptures(previous, CaptureLibrary.Folder);
            message += failed == 0 ? $" Moved {moved} capture{(moved == 1 ? "" : "s")}."
                : $" Moved {moved}; {failed} couldn't be moved and stay in the old folder.";
        }
        else if (count > 0)
            message += " Earlier captures stay in the previous folder.";
        SetStatus(FolderStatus, message, warning: false);
    }

    // ---- start with Windows -------------------------------------------------------------------

    bool _showingStartup;

    /// <summary>Reads the registry each time, so a change made in Windows' Startup apps shows up here.</summary>
    void ShowStartup()
    {
        _showingStartup = true;
        StartWithWindowsToggle.IsChecked = StartupRegistration.IsEnabled;
        _showingStartup = false;
    }

    void StartWithWindows_Changed(object sender, RoutedEventArgs e)
    {
        if (_showingStartup)
            return;
        bool enable = StartWithWindowsToggle.IsChecked == true;
        try
        {
            StartupRegistration.SetEnabled(enable);
            SetStatus(StartupStatus, enable
                ? "Pixora will start in the notification area the next time you sign in."
                : "Pixora won't start when you sign in.", warning: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            SetStatus(StartupStatus, $"Windows didn't allow the change: {ex.Message}", warning: true);
        }
        ShowStartup();
    }

    void SetStatus(TextBlock target, string text, bool warning)
    {
        target.Text = text;
        target.Foreground = (Brush)FindResource(warning ? "SparkBrush" : "SkyBrush");
        target.Visibility = Visibility.Visible;
    }
}
