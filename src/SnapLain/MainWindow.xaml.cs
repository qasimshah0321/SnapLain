using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SnapLain.Capture;
using SnapLain.Capture.Recording;
using SnapLain.Editor;
using SnapLain.Editor.Model;
using SnapLain.IO;
using SnapLain.Settings;
using SnapLain.Theme;
using static SnapLain.Native.NativeMethods;

namespace SnapLain;

/// <summary>One row of the capture history.</summary>
public sealed record CaptureItem(string Path, string Name, string Detail, ImageSource? Thumbnail)
{
    public bool IsVideo => CaptureLibrary.IsVideo(Path);
    public bool IsAudio => CaptureLibrary.IsAudio(Path);

    /// <summary>A recording (video or sound): played in the default app and copied as a file.</summary>
    public bool IsMedia => IsVideo || IsAudio;

    // Screen readers name list rows by ToString; the record default would print every member, thumbnail included.
    public override string ToString() => $"{Name}, {Detail}";
}

public partial class MainWindow : Window
{
    const int CaptureHotkeyId = 0x5058; // "PX"
    const int RecordHotkeyId = 0x5059;
    const int MaxHistory = 200;
    const int ThumbWidth = 208, ThumbHeight = 128; // 2× the list's 104×64 tile, for high-DPI screens

    // Thumbnails keyed by path and write time, so refreshing the list only decodes new files.
    readonly Dictionary<(string, DateTime), (ImageSource? Thumb, int Width, int Height, TimeSpan? Length)> _thumbs = new();
    IntPtr _hwnd;
    TrayIcon? _tray;
    readonly Dictionary<HotkeyKind, Hotkey> _activeHotkeys = new();
    ScreenRecorder? _recorder;
    RecordingHud? _recordingHud;
    bool _busy;
    bool _exiting;
    int _refreshVersion;

    public MainWindow()
    {
        InitializeComponent();
        Theme.WindowFit.ToWorkArea(this);
        DarkChrome.Apply(this);
        ShowFolder();
        ShowCaptureDelay();
        CaptureLibrary.Changed += () => Dispatcher.Invoke(ShowFolder);
        CaptureLibrary.Changed += () => _ = RefreshCapturesAsync();
        Activated += (_, _) => _ = RefreshCapturesAsync();
        PinWindow.EditRequested += image => new EditorWindow(new SnapDocument(image), capturedAt: DateTime.Now).Show();
        // The capture cards are in one row when there's room, two rows of four in a narrow window.
        int cards = Meetings.Meetings.Enabled ? 8 : 7;
        MeetingCard.Visibility = Meetings.Meetings.Enabled ? Visibility.Visible : Visibility.Collapsed;
        CaptureCards.Columns = cards;
        CapturesPage.SizeChanged += (_, e) => CaptureCards.Columns = e.NewSize.Width < 760 ? 4 : cards;
        _ = CheckForUpdatesLaterAsync();
    }

    /// <summary>
    /// Once a day, a little after starting, asks GitHub whether a newer SnapLain is out; if so, says so from the tray.
    /// Settings › Updates installs it. Failing to reach GitHub is ignored: the next start tries again.
    /// </summary>
    async Task CheckForUpdatesLaterAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(20));
        if (!UpdateService.IsCheckDue)
            return;
        try
        {
            if (await UpdateService.CheckAsync() is UpdateInfo update)
                Notify($"SnapLain {update.Version.ToString(3)} is available", "Open Settings › Updates to download and install it.");
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException
                                       or InvalidDataException or IOException)
        {
        }
    }

    /// <summary>The capture shortcut currently registered with Windows; null if none could be.</summary>
    public Hotkey? ActiveHotkey => ActiveHotkeyFor(HotkeyKind.Capture);

    /// <summary>The shortcut of that kind currently registered with Windows; null if none could be.</summary>
    public Hotkey? ActiveHotkeyFor(HotkeyKind kind) => _activeHotkeys.TryGetValue(kind, out var hotkey) ? hotkey : null;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_hwnd).AddHook(WndProc);
        _tray = new TrayIcon(this);

        foreach (var kind in new[] { HotkeyKind.Capture, HotkeyKind.Record })
        {
            var configured = AppSettings.Current.GetHotkey(kind);
            if (!configured.IsValid)
                AppSettings.Current.SetHotkey(kind, configured = Hotkey.DefaultFor(kind));
            if (Register(kind, configured))
                _activeHotkeys[kind] = configured;
        }
        ShowHotkey();
    }

    /// <summary>Closing the window only hides it: SnapLain keeps running in the notification area.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_exiting)
            return;
        e.Cancel = true;
        Hide();
        if (!AppSettings.Current.TrayHintShown)
        {
            _tray?.ShowNotification("SnapLain is still running",
                ActiveHotkey is Hotkey hotkey
                    ? $"Press {hotkey} to capture, or use the SnapLain icon in the notification area. Right-click it to exit."
                    : "Use the SnapLain icon in the notification area to capture. Right-click it to exit.");
            AppSettings.Current.TrayHintShown = true;
            AppSettings.Current.Save();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        UnregisterHotKey(_hwnd, CaptureHotkeyId);
        UnregisterHotKey(_hwnd, RecordHotkeyId);
        _tray?.Dispose();
        base.OnClosed(e);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() is CaptureHotkeyId or RecordHotkeyId)
        {
            var kind = wParam.ToInt32() == CaptureHotkeyId ? HotkeyKind.Capture : HotkeyKind.Record;
            if (SettingsPage.IsRecording && IsActive)
                SettingsPage.OnActiveHotkeyPressed(kind);
            else if (kind == HotkeyKind.Record)
                RecordScreen();
            else if (_recorder is not null)
                _recorder.Stop(); // while recording, the capture shortcut ends the recording too
            else
                CaptureRegion();
            handled = true;
        }
        return IntPtr.Zero;
    }

    // ---- shortcuts -----------------------------------------------------------------------------

    static int IdOf(HotkeyKind kind) => kind == HotkeyKind.Capture ? CaptureHotkeyId : RecordHotkeyId;

    bool Register(HotkeyKind kind, Hotkey hotkey) =>
        RegisterHotKey(_hwnd, IdOf(kind), hotkey.NativeModifiers | MOD_NOREPEAT, hotkey.VirtualKey);

    /// <summary>
    /// Makes <paramref name="hotkey"/> the global shortcut of that kind. If another app already owns it,
    /// returns false and the current shortcut stays active.
    /// </summary>
    public bool ChangeHotkey(HotkeyKind kind, Hotkey hotkey)
    {
        var current = ActiveHotkeyFor(kind);
        if (current == hotkey)
            return true;
        if (current is not null)
            UnregisterHotKey(_hwnd, IdOf(kind));
        bool changed = Register(kind, hotkey);
        if (changed)
            _activeHotkeys[kind] = hotkey;
        else if (current is Hotkey previous && !Register(kind, previous))
            _activeHotkeys.Remove(kind);
        ShowHotkey();
        return changed;
    }

    void ShowHotkey()
    {
        string? capture = ActiveHotkey?.ToString();
        string? record = ActiveHotkeyFor(HotkeyKind.Record)?.ToString();
        HotkeyText.Text = capture is null
            ? $"{AppSettings.Current.CaptureHotkey} is in use by another app — choose another in Settings"
            : record is null ? $"Press {capture} anywhere to capture"
            : $"Press {capture} anywhere to capture  ·  {record} to record";
        CaptureCard.ToolTip = capture is not null ? $"Drag a region or click a window ({capture})" : "Drag a region or click a window";
        RecordCard.ToolTip = record is not null
            ? $"Record a region or window as an MP4 video, with your voice ({record} starts and stops)"
            : "Record a region or window as an MP4 video, with your voice";
        _tray?.SetHotkey(capture, record);
    }

    // ---- window and tray -----------------------------------------------------------------------

    /// <summary>Brings the window back from the tray (or from behind other windows).</summary>
    public void ShowFromTray(bool settings = false)
    {
        if (settings)
            SettingsTab.IsChecked = true;
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>Quits SnapLain: closes the editors (each keeps its capture), then the window and tray icon.</summary>
    public void ExitApplication()
    {
        FinishRecording();
        foreach (var window in Application.Current.Windows.OfType<Window>().Where(w => w != this).ToList())
            window.Close();
        if (Application.Current.Windows.OfType<Window>().Any(w => w != this))
        {
            ShowFromTray(); // an editor with unsaved changes was kept open
            return;
        }
        _exiting = true;
        Close();
        Application.Current.Shutdown();
    }

    /// <summary>Shows a Windows notification from the tray icon.</summary>
    public void Notify(string title, string text) => _tray?.ShowNotification(title, text);

    /// <summary>Windows is signing out: keep what is open in capture editors and let the window close.</summary>
    public void PrepareForSessionEnd()
    {
        FinishRecording();
        foreach (var editor in CaptureEditors())
            editor.AutoSave();
        _exiting = true;
    }

    void Page_Checked(object sender, RoutedEventArgs e)
    {
        if (CapturesPage is null || SettingsPage is null)
            return; // raised while the window is still being built
        bool settings = SettingsTab.IsChecked == true;
        SettingsPage.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
        CapturesPage.Visibility = settings ? Visibility.Collapsed : Visibility.Visible;
        if (settings)
            SettingsPage.Refresh();
    }

    void ShowFolder()
    {
        FolderText.Text = CaptureLibrary.Folder;
        FolderText.ToolTip = CaptureLibrary.Folder;
    }

    // ---- captures ------------------------------------------------------------------------------

    public void CaptureRegion() => _ = RunCapture(hide => CaptureService.CaptureInteractiveAsync(hide));

    public void CaptureScrolling() => _ = RunCapture(hide => CaptureService.CaptureScrollingAsync(hide));

    public void CaptureFullscreen() => _ = RunCapture(async hide => await CaptureService.CaptureFullscreenAsync(hide));

    /// <summary>Captures the area captured (or recorded) last time again, at once: for before/after shots.</summary>
    public void CaptureLastRegion()
    {
        if (CaptureService.LastArea is null)
        {
            Notify("No area to repeat yet", "Capture or record an area first. Then this captures the same area again in one go.");
            return;
        }
        _ = RunCapture(async hide =>
        {
            var image = await CaptureService.CaptureLastAreaAsync(hide);
            if (image is null)
                Notify("The last area isn't on screen", "It was on a monitor that isn't connected now. Capture an area to start again.");
            return image;
        });
    }

    public void CaptureDelayed() => _ = RunCapture(hide => CaptureService.CaptureInteractiveAsync(hide, AppSettings.Current.CaptureDelaySeconds));

    /// <summary>Shows the chosen delay on the delayed-capture card (and in the tray menu, which reads it when opened).</summary>
    public void ShowCaptureDelay()
    {
        int seconds = AppSettings.Current.CaptureDelaySeconds;
        DelayCardTitle.Text = $"In {seconds} s";
        DelayCard.ToolTip = $"Wait {seconds} second{(seconds == 1 ? "" : "s")}, then capture (open menus first) · change the delay in Settings";
    }

    void Capture_Click(object sender, RoutedEventArgs e) => CaptureRegion();

    void RepeatArea_Click(object sender, RoutedEventArgs e) => CaptureLastRegion();

    void Scrolling_Click(object sender, RoutedEventArgs e) => CaptureScrolling();

    void Fullscreen_Click(object sender, RoutedEventArgs e) => CaptureFullscreen();

    void Delayed_Click(object sender, RoutedEventArgs e) => CaptureDelayed();

    void CopyText_Click(object sender, RoutedEventArgs e) => CaptureText();

    void Pin_Click(object sender, RoutedEventArgs e) => CapturePin();

    /// <summary>
    /// Capture and pin: drag a region (or click a window) and it stays on top of every window, exactly where it was,
    /// until closed. Nothing opens in the editor and nothing is saved, unless asked for from the pin.
    /// </summary>
    public async void CapturePin()
    {
        if (_busy)
            return;
        _busy = true;
        try
        {
            if (await CaptureService.CaptureAreaAsync(IsVisible ? this : null, 0,
                    "Drag the area to pin on top, or click a window  ·  Esc to cancel") is { } shot)
                PinWindow.Pin(shot.Image, shot.ScreenArea);
        }
        finally
        {
            _busy = false;
        }
    }

    void PinItem_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not CaptureItem { IsMedia: false } item)
            return;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(item.Path);
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            PinWindow.Pin(image);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException)
        {
            MessageBox.Show(this, $"Couldn't pin {item.Name}:\n{ex.Message}", "SnapLain", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = EditorWindow.OpenFilter };
        if (dialog.ShowDialog(this) == true)
            EditorWindow.OpenFile(dialog.FileName, this);
    }

    /// <summary>
    /// Starting a capture saves the previous capture to the screenshot folder and hides its editor,
    /// so it stays out of the new shot. A successful capture replaces it; a cancelled one brings it back.
    /// </summary>
    async Task RunCapture(Func<Window?, Task<BitmapSource?>> capture)
    {
        if (_busy)
            return;
        _busy = true;
        var previous = CaptureEditors();
        foreach (var editor in previous)
        {
            editor.AutoSave();
            CaptureService.HideForCapture(editor);
        }
        bool replaced = false;
        try
        {
            // The window is hidden for the shot only if it is showing; started from the tray it stays hidden.
            if (await capture(IsVisible ? this : null) is BitmapSource image)
            {
                if (AppSettings.Current.AfterCapture == AfterCapture.Edit)
                {
                    foreach (var editor in previous)
                        editor.Close();
                    replaced = true;
                    new EditorWindow(new SnapDocument(image), capturedAt: DateTime.Now).Show();
                }
                else
                {
                    AfterCaptureWithoutEditor(image, AppSettings.Current.AfterCapture); // open editors stay as they were
                }
            }
        }
        finally
        {
            if (!replaced)
                foreach (var editor in previous)
                    CaptureService.ShowAfterCapture(editor);
            _busy = false;
        }
    }

    /// <summary>
    /// Settings › After a capture, other than opening the editor: the screenshot is kept in Recent captures, then
    /// copied or pinned as chosen, and a notification says what happened.
    /// </summary>
    void AfterCaptureWithoutEditor(BitmapSource image, AfterCapture choice)
    {
        string path = CaptureLibrary.NewPath(DateTime.Now);
        bool kept;
        try
        {
            CaptureLibrary.Save(path, image);
            kept = true;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            kept = false;
        }
        string where = kept ? "It's in Recent captures, to edit later." : $"It couldn't be saved to {CaptureLibrary.Folder}.";
        string size = $"{image.PixelWidth} × {image.PixelHeight}";
        switch (choice)
        {
            case AfterCapture.Copy:
                Notify(EditorWindow.SetClipboardImage(image) ? $"Screenshot copied ({size})" : "Couldn't copy: the clipboard is busy",
                    "Paste it anywhere with Ctrl+V. " + where);
                break;
            case AfterCapture.Pin:
                PinWindow.Pin(image);
                if (!kept)
                    Notify("Screenshot pinned", where);
                break;
            default:
                Notify($"Screenshot kept ({size})", kept ? "Open it from Recent captures to edit, copy or share." : where);
                break;
        }
    }

    /// <summary>
    /// Copy text from the screen: drag over it (or click a window), and its text goes to the clipboard, read offline
    /// by Windows' own OCR. No editor opens and nothing is kept in the screenshot folder.
    /// </summary>
    public async void CaptureText()
    {
        if (_busy)
            return;
        _busy = true;
        try
        {
            if (await CaptureService.CaptureInteractiveAsync(IsVisible ? this : null) is not BitmapSource image)
                return;
            string text = await TextRecognition.RecognizeAsync(image);
            if (text.Length == 0)
            {
                // Said in a window, not a tray notification: Windows hides those when notifications are off.
                MessageBox.Show("SnapLain couldn't find any text in that area.", "SnapLain",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            bool copied = TrySetClipboardText(text);
            // The text is shown, as from the editor, so it can be checked and part of it copied.
            ShowTextResult(text, copied);
        }
        catch (TextRecognition.NoLanguageException ex)
        {
            MessageBox.Show(ex.Message, "SnapLain", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
        {
            MessageBox.Show($"The text couldn't be read: {ex.Message}", "SnapLain", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>
    /// Opens the window with the text read from the screen, over this window when it's open, else on its own
    /// (centred, with a taskbar button, since nothing else of SnapLain is on screen).
    /// </summary>
    internal TextResultWindow ShowTextResult(string text, bool copied)
    {
        var window = new TextResultWindow(text, copied);
        if (IsVisible)
            window.Owner = this;
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.ShowInTaskbar = true;
        }
        window.Show();
        window.Activate();
        return window;
    }

    /// <summary>
    /// Puts text on the clipboard; false if another program keeps the clipboard open (WPF already retries for
    /// about a second before giving up).
    /// </summary>
    internal static bool TrySetClipboardText(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (COMException)
        {
            return false;
        }
    }

    static List<EditorWindow> CaptureEditors() =>
        Application.Current.Windows.OfType<EditorWindow>().Where(w => w.IsCapture).ToList();

    // ---- screen recording ----------------------------------------------------------------------

    public bool IsRecording => _recorder is not null;

    /// <summary>Starts a recording, or stops the one running (or counting down).</summary>
    public void RecordScreen()
    {
        if (_recorder is not null)
            _recorder.Stop();
        else if (_recordingHud is not null)
            _recordingHud.RequestStop();
        else
            _ = RunRecording();
    }

    void Record_Click(object sender, RoutedEventArgs e) => RecordScreen();
    void RecordCamera_Click(object sender, RoutedEventArgs e) => RecordCameraOnly();
    void RecordSound_Click(object sender, RoutedEventArgs e) => RecordSoundOnly();

    /// <summary>Records the camera alone (no screen): its picture is the whole video. Stops the recording running, if any.</summary>
    public void RecordCameraOnly() => RecordOrStop(RecordingSource.Camera);

    /// <summary>Records sound alone (the microphone and/or the computer's sound) to an .m4a. Stops the recording running, if any.</summary>
    public void RecordSoundOnly() => RecordOrStop(RecordingSource.Sound);

    void RecordOrStop(RecordingSource source)
    {
        if (_recorder is not null || _recordingHud is not null)
            RecordScreen(); // stops it
        else
            _ = RunRecording(source);
    }

    // ---- meetings ------------------------------------------------------------------------------

    void Meeting_Click(object sender, RoutedEventArgs e)
    {
        MeetingMenu.PlacementTarget = MeetingCard;
        MeetingMenu.IsOpen = true;
    }

    void StartMeeting_Click(object sender, RoutedEventArgs e) => StartMeeting();
    void JoinMeeting_Click(object sender, RoutedEventArgs e) => JoinMeeting();

    public void StartMeeting() => _ = Meetings.Meetings.StartAsync(this);
    void PersonalMeeting_Click(object sender, RoutedEventArgs e) => StartPersonalMeeting();
    public void StartPersonalMeeting() => _ = Meetings.Meetings.StartPersonalAsync(this);
    void ScheduleMeeting_Click(object sender, RoutedEventArgs e) => ScheduleMeeting();
    public void ScheduleMeeting() => _ = Meetings.Meetings.ScheduleAsync(this);
    public void JoinMeeting() => Meetings.Meetings.Join(this);

    /// <summary>
    /// Pick an area, count down, record until Stop, then save the MP4 to the screenshot folder. SnapLain's
    /// window stays out of the way meanwhile; the toolbar and outline are left out of the video.
    /// Camera-only and sound-only recordings skip picking an area: the toolbar shows on the screen with the pointer,
    /// with the camera's bubble as a preview, and the sound choices from the last recording.
    /// </summary>
    async Task RunRecording(RecordingSource source = RecordingSource.Screen)
    {
        if (_busy)
            return;
        _busy = true;
        bool wasVisible = IsVisible;
        CaptureService.HideForCapture(this);
        RecordingHud? hud = null;
        RecordingFrame? frame = null;
        try
        {
            if ((source == RecordingSource.Screen ? await CaptureService.PickAreaToRecordAsync() : WithoutArea(source)) is not RecordingRequest request)
                return;
            var area = request.Area;
            if (area.Width < 16 || area.Height < 16)
            {
                MessageBox.Show("Pick an area at least 16 × 16 pixels to record.", "SnapLain", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (source == RecordingSource.Screen)
            {
                frame = new RecordingFrame(area);
                frame.Show();
            }
            hud = new RecordingHud(area, request.Microphone, request.SystemSound, request.Camera);
            hud.SetShortcut(ActiveHotkeyFor(HotkeyKind.Record)?.ToString());
            _recordingHud = hud;
            hud.Show();
            // The camera opens first, so its bubble can be placed during the countdown.
            var camera = request.Camera ? OpenCamera(area, hud) : null;
            if (!await hud.CountdownAsync(request.Countdown ? 3 : 0))
            {
                _cameraBubble?.Close(); // cancelled before recording: nothing to keep the camera on for
                return;
            }

            string path = CaptureLibrary.NewPath(DateTime.Now, source == RecordingSource.Sound ? ".m4a" : ".mp4");
            Directory.CreateDirectory(CaptureLibrary.Folder);
            CaptureLibrary.DeleteUnfinishedRecordings();
            var settings = AppSettings.Current;
            // Camera only: the camera is the whole picture, so it isn't drawn as a bubble on top as well.
            var recorder = new ScreenRecorder(area, path, request.Microphone, request.SystemSound,
                source == RecordingSource.Screen ? camera : null,
                new RecordingOptions(settings.CursorHighlight, settings.ClickRings, settings.ReduceNoise,
                    settings.RecordFramesPerSecond, settings.RecordQuality, settings.ShowKeystrokes, source),
                source == RecordingSource.Camera ? camera?.Frames : null);
            hud.StopRequested += recorder.Stop;
            hud.PauseChanged += paused => recorder.IsPaused = paused;
            _recorder = recorder;
            _tray?.SetRecording(true);

            var ticker = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            ticker.Tick += (_, _) => hud.Elapsed = recorder.Elapsed;
            ticker.Start();
            try
            {
                recorder.Start();
                var problems = await recorder.Started;
                if (problems.Count > 0)
                {
                    // Recording goes on without that sound; say so now rather than when the video turns out silent.
                    hud.ShowSources(request.Microphone && !problems.Any(p => p.Contains("microphone")),
                        request.SystemSound && !problems.Any(p => p.Contains("system sound")), camera?.IsShown == true);
                    Notify("Recording without some sound", string.Join("\n", problems));
                }
                await Task.WhenAny(recorder.Completion, WhenStopped(hud, recorder));
                hud.ShowSaving();
                var length = await recorder.Completion;
                CaptureLibrary.NotifyChanged();
                Notify(source == RecordingSource.Sound ? "Sound recording saved" : "Recording saved",
                    $"{Path.GetFileName(path)}  ·  {FormatDuration(length)}. Click to open SnapLain.");
            }
            catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or OutOfMemoryException)
            {
                MessageBox.Show($"The recording failed and couldn't be saved:\n{ex.Message}", "SnapLain", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                ticker.Stop();
            }
        }
        finally
        {
            _recorder = null;
            _recordingHud = null;
            _tray?.SetRecording(false);
            hud?.Close();
            frame?.Close();
            _cameraBubble?.EndRecording(); // stays on screen until its × is clicked
            if (wasVisible)
                CaptureService.ShowAfterCapture(this);
            _busy = false;
        }
    }

    /// <summary>
    /// A camera-only or sound-only recording: no area to pick. The toolbar goes on the screen with the pointer; the
    /// sound is as chosen last time (sound only always has some: the microphone, if both were off).
    /// </summary>
    static RecordingRequest WithoutArea(RecordingSource source)
    {
        var settings = AppSettings.Current;
        var screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        bool microphone = settings.RecordMicrophone, systemSound = settings.RecordSystemSound;
        if (source == RecordingSource.Sound && !microphone && !systemSound)
            microphone = true;
        return new RecordingRequest(new Int32Rect(screen.X, screen.Y, screen.Width, screen.Height), microphone, systemSound,
            settings.RecordCountdown, Camera: source == RecordingSource.Camera);
    }

    CameraBubble? _cameraBubble;

    /// <summary>
    /// Opens the camera and its bubble over the area, at the place and size it was last left. A camera that
    /// won't start says why in the bubble and a notification; the recording goes on without it.
    /// </summary>
    CameraOverlay OpenCamera(Int32Rect area, RecordingHud hud)
    {
        _cameraBubble?.Close(); // one left open from the last recording
        var settings = AppSettings.Current;
        var webcam = new Webcam(settings.CameraId);
        // Everything after the camera (bubble and video) sees the frames with the chosen background.
        var camera = new CameraBackgroundEffect(webcam, settings.CameraBackground, settings.CameraBackgroundPicture, settings.CameraMirror);
        camera.ProblemFound += problem => Dispatcher.BeginInvoke(() => Notify("Camera background", problem));
        var overlay = new CameraOverlay(camera);
        var bubble = new CameraBubble(camera, overlay, area, settings.CameraShape, settings.CameraSize, settings.CameraMirror,
            settings.CameraX, settings.CameraY);
        // Right-click the bubble to change the background, while the countdown runs or while recording.
        bubble.ContextMenu = new ContextMenu();
        bubble.ContextMenuOpening += (_, _) =>
        {
            bubble.ContextMenu.Items.Clear();
            foreach (var item in SettingsView.BackgroundMenu(null, () =>
                     {
                         camera.SetBackground(settings.CameraBackground, settings.CameraBackgroundPicture);
                         settings.Save();
                     }))
                bubble.ContextMenu.Items.Add(item);
        };
        bubble.PlacementChanged += (x, y, size) =>
        {
            settings.CameraX = x;
            settings.CameraY = y;
            settings.CameraSize = size;
            settings.Save();
        };
        bubble.Closed += (_, _) =>
        {
            if (_cameraBubble == bubble)
                _cameraBubble = null;
            hud.HideCamera();
        };
        _cameraBubble = bubble;
        bubble.Show();
        webcam.Start();
        _ = ReportCameraProblem(webcam, bubble, hud);
        return overlay;
    }

    async Task ReportCameraProblem(Webcam webcam, CameraBubble bubble, RecordingHud hud)
    {
        try
        {
            await webcam.Started;
        }
        catch (WebcamException ex)
        {
            bubble.ShowProblem(ex.Message);
            hud.HideCamera();
            Notify("Recording without the camera", ex.Message);
        }
    }

    /// <summary>Completes once Stop is pressed (on the toolbar, in the tray menu, or with the capture shortcut).</summary>
    static async Task WhenStopped(RecordingHud hud, ScreenRecorder recorder)
    {
        while (!hud.StopPressed && !recorder.IsStopping)
            await Task.Delay(100);
    }

    /// <summary>Exiting or signing out mid-recording: stop and wait for the file to be completed.</summary>
    void FinishRecording()
    {
        if (_recorder is not { } recorder)
            return;
        recorder.Stop();
        try
        {
            recorder.Completion.Wait(TimeSpan.FromSeconds(15));
        }
        catch (AggregateException)
        {
            // Nothing more can be saved; the partial file was removed.
        }
    }

    static string FormatDuration(TimeSpan time) =>
        time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");

    // ---- capture history -------------------------------------------------------------------

    async Task RefreshCapturesAsync()
    {
        int version = ++_refreshVersion;
        var items = await Task.Run(() => CaptureLibrary.List(MaxHistory).Select(LoadItem).ToList());
        Dispatcher.Invoke(() => ShowCaptures(items, version));
    }

    void ShowCaptures(List<CaptureItem> items, int version)
    {
        if (version != _refreshVersion)
            return; // a newer refresh superseded this one

        string? selected = (CaptureList.SelectedItem as CaptureItem)?.Path;
        CaptureList.ItemsSource = items;
        CaptureList.SelectedItem = items.FirstOrDefault(i => i.Path == selected);
        CountText.Text = items.Count.ToString();
        EmptyState.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    CaptureItem LoadItem(CaptureEntry entry)
    {
        var file = new FileInfo(entry.Path);
        var key = (entry.Path, file.LastWriteTimeUtc);
        (ImageSource? Thumb, int Width, int Height, TimeSpan? Length) info;
        lock (_thumbs)
        {
            if (!_thumbs.TryGetValue(key, out info))
                _thumbs[key] = info = CaptureLibrary.IsVideo(entry.Path) ? LoadVideoThumbnail(entry.Path)
                    : CaptureLibrary.IsAudio(entry.Path) ? LoadAudioInfo(entry.Path)
                    : LoadThumbnail(entry.Path);
        }

        string size = info.Width > 0 ? $"{info.Width} × {info.Height}  ·  " : "";
        string length = info.Length is TimeSpan t ? $"{FormatDuration(t)}  ·  " : "";
        string detail = $"{FriendlyTime(entry.TakenAt)}  ·  {size}{length}{FormatBytes(file.Exists ? file.Length : 0)}";
        return new CaptureItem(entry.Path, entry.Name, detail, info.Thumb);
    }

    /// <summary>The Windows thumbnail of a recording (a frame from it), with its size and length.</summary>
    static (ImageSource?, int, int, TimeSpan?) LoadVideoThumbnail(string path)
    {
        try
        {
            var file = Windows.Storage.StorageFile.GetFileFromPathAsync(path).AsTask().GetAwaiter().GetResult();
            var video = file.Properties.GetVideoPropertiesAsync().AsTask().GetAwaiter().GetResult();
            using var thumbnail = file.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.SingleItem, ThumbWidth,
                Windows.Storage.FileProperties.ThumbnailOptions.ResizeThumbnail).AsTask().GetAwaiter().GetResult();
            using var stream = thumbnail.AsStreamForRead();
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            return (Detach(frame), (int)video.Width, (int)video.Height, video.Duration);
        }
        catch (Exception ex) when (ex is IOException or COMException or UnauthorizedAccessException or NotSupportedException or FileFormatException)
        {
            return (null, 0, 0, null);
        }
    }

    /// <summary>A sound recording's length; it has no picture to show.</summary>
    static (ImageSource?, int, int, TimeSpan?) LoadAudioInfo(string path)
    {
        try
        {
            var file = Windows.Storage.StorageFile.GetFileFromPathAsync(path).AsTask().GetAwaiter().GetResult();
            var music = file.Properties.GetMusicPropertiesAsync().AsTask().GetAwaiter().GetResult();
            return (null, 0, 0, music.Duration);
        }
        catch (Exception ex) when (ex is IOException or COMException or UnauthorizedAccessException or NotSupportedException)
        {
            return (null, 0, 0, null);
        }
    }

    /// <summary>Decodes a small copy of the image's top-left area, detached from the full-size bitmap.</summary>
    static (ImageSource?, int, int, TimeSpan?) LoadThumbnail(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            int width = frame.PixelWidth, height = frame.PixelHeight;

            var scaled = new BitmapImage();
            scaled.BeginInit();
            scaled.UriSource = new Uri(path);
            scaled.CacheOption = BitmapCacheOption.OnLoad;
            scaled.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            scaled.DecodePixelWidth = Math.Min(ThumbWidth, width);
            scaled.EndInit();

            // Tall captures (scrolling) would keep a long strip in memory; keep only what the tile shows.
            var visible = new Int32Rect(0, 0, scaled.PixelWidth, Math.Min(scaled.PixelHeight, ThumbHeight * 2));
            return (Detach(new CroppedBitmap(scaled, visible)), width, height, null);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or FileFormatException)
        {
            return (null, 0, 0, null);
        }
    }

    /// <summary>
    /// A frozen copy of just the pixels. Thumbnails are decoded on a worker thread; a decoded frame keeps its
    /// decoder, which belongs to that thread and throws if the UI thread touches it.
    /// </summary>
    static BitmapSource Detach(BitmapSource source)
    {
        var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        var copy = BitmapSource.Create(bgra.PixelWidth, bgra.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        copy.Freeze();
        return copy;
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

    void CaptureList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as DependencyObject)?.FindAncestor<ListBoxItem>() is { DataContext: CaptureItem item })
            OpenItem(item);
    }

    void CaptureList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && CaptureList.SelectedItem is CaptureItem item)
            OpenItem(item);
    }

    void EditItem_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is CaptureItem item)
            OpenItem(item);
    }

    void EditVideo_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is CaptureItem item)
            VideoEditor.VideoEditorWindow.OpenFile(item.Path, this);
    }

    /// <summary>Images open in the editor; recordings play in the default video (or music) app.</summary>
    void OpenItem(CaptureItem item)
    {
        if (!item.IsMedia)
        {
            EditorWindow.OpenFile(item.Path, this);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            MessageBox.Show(this, $"Couldn't play {item.Name}:\n{ex.Message}", "SnapLain", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void CopyItem_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not CaptureItem item)
            return;
        if (item.IsMedia)
        {
            // As a file, the way Explorer copies it, so it pastes into chats, mail and folders.
            Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { item.Path });
            return;
        }
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(item.Path);
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            var opaque = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
            opaque.Freeze();
            Clipboard.SetImage(opaque);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException)
        {
            MessageBox.Show(this, $"Couldn't copy {item.Name}:\n{ex.Message}", "SnapLain", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void RevealItem_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is CaptureItem item)
            Process.Start("explorer.exe", $"/select,\"{item.Path}\"");
    }

    void OpenFolder_Click(object sender, RoutedEventArgs e) => OpenCaptureFolder();

    public void OpenCaptureFolder()
    {
        try
        {
            Directory.CreateDirectory(CaptureLibrary.Folder);
            Process.Start("explorer.exe", $"\"{CaptureLibrary.Folder}\"");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Couldn't open {CaptureLibrary.Folder}:\n{ex.Message}", "SnapLain", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    static CaptureItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as CaptureItem;
}

static class VisualTreeExtensions
{
    public static T? FindAncestor<T>(this DependencyObject node) where T : DependencyObject
    {
        for (var current = node; current is not null;
             current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
            if (current is T match)
                return match;
        return null;
    }
}
