using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using SnapLain.IO;

namespace SnapLain.Settings;

/// <summary>The Settings page of the main window: shortcuts, recording sound and screenshot folder.</summary>
public partial class SettingsView : UserControl
{
    const string RecordingPrompt = "Press the new shortcut…";

    public SettingsView()
    {
        InitializeComponent();
        MeetingsCard.Visibility = Meetings.Meetings.Enabled ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) => Refresh();
        CaptureLibrary.Changed += () => Dispatcher.Invoke(ShowFolder);
        _meterTimer.Tick += (_, _) => UpdateMeters();
        UpdateService.AvailableChanged += () => Dispatcher.Invoke(ShowUpdates);
        IsVisibleChanged += (_, _) => { if (IsVisible) StartMeters(); else StopMeters(); };
        Unloaded += (_, _) => StopMeters();
    }

    /// <summary>True while a shortcut box is waiting for a key combination.</summary>
    public bool IsRecording => _editing is not null;

    HotkeyKind? _editing;

    MainWindow? Host => Window.GetWindow(this) as MainWindow;

    public void Refresh()
    {
        ShowShortcuts();
        ShowFolder();
        ShowStartup();
        ShowRecording();
        ShowDelay();
        ShowAfterCapture();
        ShowUpdates();
        foreach (var kind in new[] { HotkeyKind.Capture, HotkeyKind.Record })
        {
            var configured = AppSettings.Current.GetHotkey(kind);
            if (Host is MainWindow host && host.ActiveHotkeyFor(kind) != configured)
            {
                SetStatus(ShortcutStatus, $"{configured} is used by another app, so it isn't active. Choose a different shortcut.", warning: true);
                break;
            }
        }
    }

    // ---- shortcuts ---------------------------------------------------------------------------

    static HotkeyKind KindOf(object sender) => (string)((FrameworkElement)sender).Tag == "Record" ? HotkeyKind.Record : HotkeyKind.Capture;

    TextBox BoxFor(HotkeyKind kind) => kind == HotkeyKind.Capture ? ShortcutBox : RecordShortcutBox;

    static string Verb(HotkeyKind kind) => kind == HotkeyKind.Capture ? "capture" : "start and stop recording";

    void ShowShortcuts()
    {
        foreach (var kind in new[] { HotkeyKind.Capture, HotkeyKind.Record })
            BoxFor(kind).Text = _editing == kind ? RecordingPrompt : AppSettings.Current.GetHotkey(kind).ToString();
        PrintScreenHint.Visibility = AppSettings.Current.CaptureHotkey.Key == Key.Snapshot || AppSettings.Current.RecordHotkey.Key == Key.Snapshot
            ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShortcutBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _editing = KindOf(sender);
        ShowShortcuts();
        SetStatus(ShortcutStatus, "Press the keys together, for example Ctrl+Shift+S. Esc cancels.", warning: false);
    }

    void ShortcutBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _editing = null;
        ShowShortcuts();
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
            ((TextBox)sender).Text = Hotkey.Partial(modifiers);
        else if (key is not (Key.Snapshot or Key.ImeProcessed or Key.DeadCharProcessed))
            Apply(KindOf(sender), new Hotkey(modifiers, key)); // Print Screen only arrives as a key-up
    }

    void ShortcutBox_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Snapshot)
        {
            e.Handled = true;
            Apply(KindOf(sender), new Hotkey(Keyboard.Modifiers, key));
        }
        else if (Hotkey.IsModifierKey(key) && IsRecording)
            ((TextBox)sender).Text = Keyboard.Modifiers == ModifierKeys.None ? RecordingPrompt : Hotkey.Partial(Keyboard.Modifiers);
    }

    /// <summary>
    /// Active shortcuts never reach the box (Windows delivers them as hotkeys), so the window forwards the one pressed.
    /// </summary>
    public void OnActiveHotkeyPressed(HotkeyKind pressed)
    {
        if (_editing is not HotkeyKind editing)
            return;
        if (pressed != editing)
        {
            if (BoxFor(editing).IsKeyboardFocused)
                BoxFor(editing).Text = RecordingPrompt;
            SetStatus(ShortcutStatus, $"{AppSettings.Current.GetHotkey(pressed)} is already the shortcut to {Verb(pressed)}. Choose a different one.", warning: true);
            return;
        }
        StopRecording();
        SetStatus(ShortcutStatus, $"{AppSettings.Current.GetHotkey(pressed)} is already your shortcut.", warning: false);
    }

    void ResetShortcut_Click(object sender, RoutedEventArgs e) => Apply(KindOf(sender), Hotkey.DefaultFor(KindOf(sender)));

    void Apply(HotkeyKind kind, Hotkey hotkey)
    {
        if (!hotkey.IsValid)
        {
            BoxFor(kind).Text = RecordingPrompt;
            SetStatus(ShortcutStatus, "Add Ctrl, Alt, Shift or Win to that key. Only F1–F24, Print Screen, Pause and Scroll Lock work on their own.", warning: true);
            return;
        }
        var other = kind == HotkeyKind.Capture ? HotkeyKind.Record : HotkeyKind.Capture;
        if (AppSettings.Current.GetHotkey(other) == hotkey)
        {
            if (IsRecording)
                BoxFor(kind).Text = RecordingPrompt;
            SetStatus(ShortcutStatus, $"{hotkey} is already the shortcut to {Verb(other)}. Choose a different one.", warning: true);
            return;
        }
        if (Host?.ChangeHotkey(kind, hotkey) != true)
        {
            if (IsRecording)
                BoxFor(kind).Text = RecordingPrompt;
            SetStatus(ShortcutStatus, $"{hotkey} is already used by another app. Try a different combination.", warning: true);
            return;
        }

        AppSettings.Current.SetHotkey(kind, hotkey);
        bool saved = AppSettings.Current.Save();
        StopRecording();
        SetStatus(ShortcutStatus, saved
            ? $"Saved. Press {hotkey} anywhere to {Verb(kind)}."
            : $"{hotkey} works now, but the setting couldn't be saved for next time.", warning: !saved);
    }

    void StopRecording()
    {
        if (ShortcutBox.IsKeyboardFocused || RecordShortcutBox.IsKeyboardFocused)
            Keyboard.ClearFocus();
        _editing = null;
        ShowShortcuts();
    }
    // ---- screen recording --------------------------------------------------------------------

    readonly System.Windows.Threading.DispatcherTimer _meterTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    Capture.Recording.AudioMixer? _meters;
    List<string> _meterProblems = new();
    double _micLevel, _soundLevel;
    bool _showingRecording;

    void ShowRecording()
    {
        ShowMeetingKey();
        _showingRecording = true;
        MicrophoneToggle.IsChecked = AppSettings.Current.RecordMicrophone;
        SystemSoundToggle.IsChecked = AppSettings.Current.RecordSystemSound;
        CountdownToggle.IsChecked = AppSettings.Current.RecordCountdown;
        CameraToggle.IsChecked = AppSettings.Current.RecordCamera;
        CameraMirrorToggle.IsChecked = AppSettings.Current.CameraMirror;
        NoiseToggle.IsChecked = AppSettings.Current.ReduceNoise;
        ClickRingsToggle.IsChecked = AppSettings.Current.ClickRings;
        CursorHighlightToggle.IsChecked = AppSettings.Current.CursorHighlight;
        KeystrokesToggle.IsChecked = AppSettings.Current.ShowKeystrokes;
        AskToJoinToggle.IsChecked = AppSettings.Current.MeetingsAskToJoin;
        _showingRecording = false;
        ShowCameraChoices();
        ShowMicChoices();
        ShowVideoChoices();
    }

    // ---- video: frame rate and quality ----

    static string FrameRateName(int fps) => fps == 60 ? "60 fps (smoother)" : "30 fps";

    static string QualityName(Capture.Recording.VideoQuality quality) => quality switch
    {
        Capture.Recording.VideoQuality.Smaller => "Smaller files",
        Capture.Recording.VideoQuality.High => "High",
        _ => "Standard",
    };

    void ShowVideoChoices()
    {
        var settings = AppSettings.Current;
        FrameRateText.Text = FrameRateName(settings.RecordFramesPerSecond);
        QualityText.Text = QualityName(settings.RecordQuality);
        VideoDetail.Text = settings.RecordFramesPerSecond == 60
            ? "Smooth motion; large areas are recorded at up to 1440p"
            : "Smoothness and file size";
    }

    void VideoChoice_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var settings = AppSettings.Current;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Add(string header, string detail, bool chosen, Action choose)
        {
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = header });
            text.Children.Add(new TextBlock { Text = detail, FontSize = 11.5, Foreground = (Brush)FindResource("MutedBrush") });
            var item = new MenuItem { Header = text, IsChecked = chosen };
            item.Click += (_, _) =>
            {
                choose();
                SaveRecordingSettings();
                ShowVideoChoices();
            };
            menu.Items.Add(item);
        }
        if ((string)button.Tag == "fps")
        {
            Add(FrameRateName(30), "Fine for most screen recordings; smaller files", settings.RecordFramesPerSecond != 60, () => settings.RecordFramesPerSecond = 30);
            Add(FrameRateName(60), "Smooth scrolling, animation and games; uses more of the PC", settings.RecordFramesPerSecond == 60, () => settings.RecordFramesPerSecond = 60);
        }
        else
        {
            foreach (var (quality, detail) in new[]
            {
                (Capture.Recording.VideoQuality.Smaller, "About half the size; fine for talking over slides"),
                (Capture.Recording.VideoQuality.Standard, "Sharp text at a reasonable size"),
                (Capture.Recording.VideoQuality.High, "Small text and fine detail stay crisp; about twice the size"),
            })
                Add(QualityName(quality), detail, settings.RecordQuality == quality, () => settings.RecordQuality = quality);
        }
        menu.IsOpen = true;
    }

    // ---- meetings ----

    void ShowMeetingKey()
    {
        bool saved = Meetings.MeetingKey.Get() is not null;
        MeetingKeyInput.Password = "";
        MeetingKeyForget.Visibility = saved ? Visibility.Visible : Visibility.Collapsed;
        if (saved)
            SetStatus(MeetingStatus, "An API key is saved: Start a meeting from the main window or the tray. Paste a new key to replace it.", warning: false);
        else
            SetStatus(MeetingStatus, "No API key yet: paste one to start meetings. Joining someone else's meeting works without one.", warning: false);
        ShowPersonalLink();
    }

    void ShowPersonalLink()
    {
        string? link = AppSettings.Current.PersonalRoomUrl;
        PersonalLinkRow.Visibility = Meetings.MeetingKey.Get() is not null ? Visibility.Visible : Visibility.Collapsed;
        PersonalLinkText.Text = link ?? "Made the first time you start your personal meeting";
        PersonalLinkText.Foreground = (Brush)FindResource(link is null ? "FaintBrush" : "TextBrush");
        PersonalLinkCopy.IsEnabled = PersonalLinkNew.IsEnabled = link is not null;
    }

    void PersonalLinkCopy_Click(object sender, RoutedEventArgs e)
    {
        if (AppSettings.Current.PersonalRoomUrl is { } link)
            SetStatus(MeetingStatus, MainWindow.TrySetClipboardText(link) ? "Personal link copied." : "The clipboard is busy. Try again.", warning: false);
    }

    async void PersonalLinkNew_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(Window.GetWindow(this)!, "The current personal link will stop working, including where you've already shared it. " +
            "You'll get a new link the next time you start your personal meeting.\n\nRetire this link?", "New personal link",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
            return;
        PersonalLinkNew.IsEnabled = false;
        bool saved = await Meetings.Meetings.ResetPersonalLinkAsync();
        ShowPersonalLink();
        SetStatus(MeetingStatus, saved ? "The old link no longer works. Start your personal meeting to get a new one." : "The change couldn't be saved.", warning: !saved);
    }

    async void MeetingKeySave_Click(object sender, RoutedEventArgs e)
    {
        string key = MeetingKeyInput.Password.Trim();
        if (key.Length == 0)
        {
            SetStatus(MeetingStatus, "Paste the API key first.", warning: true);
            return;
        }
        MeetingKeySave.IsEnabled = false;
        SetStatus(MeetingStatus, "Checking the key with Daily…", warning: false);
        try
        {
            await Meetings.DailyClient.CheckKeyAsync(key);
            if (!Meetings.MeetingKey.Set(key))
            {
                SetStatus(MeetingStatus, "The key works, but couldn't be saved.", warning: true);
                return;
            }
            ShowMeetingKey();
            SetStatus(MeetingStatus, "Key saved. Start a meeting from the main window or the tray.", warning: false);
        }
        catch (Meetings.MeetingException ex)
        {
            SetStatus(MeetingStatus, ex.Message, warning: true);
        }
        finally
        {
            MeetingKeySave.IsEnabled = true;
        }
    }

    void MeetingKeyForget_Click(object sender, RoutedEventArgs e)
    {
        Meetings.MeetingKey.Set(null);
        ShowMeetingKey();
    }

    void Link_Navigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.ToString()) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
        e.Handled = true;
    }

    void RecordOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_showingRecording)
            return;
        AppSettings.Current.RecordMicrophone = MicrophoneToggle.IsChecked == true;
        AppSettings.Current.RecordSystemSound = SystemSoundToggle.IsChecked == true;
        AppSettings.Current.RecordCountdown = CountdownToggle.IsChecked == true;
        AppSettings.Current.RecordCamera = CameraToggle.IsChecked == true;
        AppSettings.Current.CameraMirror = CameraMirrorToggle.IsChecked == true;
        AppSettings.Current.ReduceNoise = NoiseToggle.IsChecked == true;
        AppSettings.Current.ClickRings = ClickRingsToggle.IsChecked == true;
        AppSettings.Current.CursorHighlight = CursorHighlightToggle.IsChecked == true;
        AppSettings.Current.ShowKeystrokes = KeystrokesToggle.IsChecked == true;
        SaveRecordingSettings();
        ShowCameraChoices();
        ShowMicChoices();
        if ((sender == MicrophoneToggle || sender == SystemSoundToggle) && IsVisible)
            StartMeters();
    }

    void AskToJoin_Changed(object sender, RoutedEventArgs e)
    {
        if (_showingRecording)
            return;
        AppSettings.Current.MeetingsAskToJoin = AskToJoinToggle.IsChecked == true;
        if (!AppSettings.Current.Save())
            SetStatus(MeetingStatus, "The change works now, but couldn't be saved for next time.", warning: true);
    }

    void SaveRecordingSettings()
    {
        if (AppSettings.Current.Save())
            RecordingStatus.Visibility = Visibility.Collapsed;
        else
            SetStatus(RecordingStatus, "The change works now, but couldn't be saved for next time.", warning: true);
    }

    // ---- microphone ----

    /// <summary>The microphone button under the switch, naming the one chosen.</summary>
    void ShowMicChoices()
    {
        var settings = AppSettings.Current;
        MicOptions.Visibility = settings.RecordMicrophone ? Visibility.Visible : Visibility.Collapsed;
        if (!settings.RecordMicrophone)
            return;
        var chosen = settings.MicrophoneId is null ? null : ListMicrophones().FirstOrDefault(m => m.Id == settings.MicrophoneId);
        MicDeviceText.Text = chosen?.Name ?? (settings.MicrophoneId is null
            ? "Windows default microphone"
            : "Windows default (the chosen microphone isn't plugged in)");
    }

    static List<Native.CoreAudio.AudioDevice> ListMicrophones()
    {
        try
        {
            return Native.CoreAudio.ListDevices(Native.CoreAudio.DataFlow.Capture);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return new();
        }
    }

    void MicDevice_Click(object sender, RoutedEventArgs e)
    {
        var settings = AppSettings.Current;
        var menu = new ContextMenu { PlacementTarget = MicDeviceButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Add(string header, string? id)
        {
            var item = new MenuItem { Header = header, IsChecked = settings.MicrophoneId == id };
            item.Click += (_, _) =>
            {
                settings.MicrophoneId = id;
                SaveRecordingSettings();
                ShowMicChoices();
                if (IsVisible)
                    StartMeters(); // the level meter now listens to the new one
            };
            menu.Items.Add(item);
        }
        Add("Windows default microphone", null);
        var microphones = ListMicrophones();
        if (microphones.Count > 0)
            menu.Items.Add(new Separator());
        foreach (var mic in microphones)
            Add(mic.Name, mic.Id);
        menu.IsOpen = true;
    }

    // ---- after a capture ----

    static string AfterCaptureName(AfterCapture choice) => choice switch
    {
        AfterCapture.Copy => "Copy to clipboard",
        AfterCapture.Save => "Just keep it",
        AfterCapture.Pin => "Pin on top",
        _ => "Open in the editor",
    };

    static string AfterCaptureDetail(AfterCapture choice) => choice switch
    {
        AfterCapture.Copy => "Ready to paste into a chat, email or document",
        AfterCapture.Save => "Nothing opens; find it in Recent captures",
        AfterCapture.Pin => "Floats on top of every window, to compare or copy from",
        _ => "Mark it up, then copy, save or share",
    };

    void ShowAfterCapture() => AfterCaptureText.Text = AfterCaptureName(AppSettings.Current.AfterCapture);

    void AfterCaptureButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = AfterCaptureButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var choice in Enum.GetValues<AfterCapture>())
        {
            var item = new MenuItem
            {
                IsChecked = AppSettings.Current.AfterCapture == choice,
                Header = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = AfterCaptureName(choice), FontWeight = FontWeights.SemiBold },
                        new TextBlock { Text = AfterCaptureDetail(choice), FontSize = 11.5, Foreground = (Brush)FindResource("MutedBrush") },
                    },
                },
            };
            item.Click += (_, _) =>
            {
                AppSettings.Current.AfterCapture = choice;
                AppSettings.Current.Save();
                ShowAfterCapture();
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    // ---- delayed capture ----

    static string Seconds(int seconds) => $"{seconds} second{(seconds == 1 ? "" : "s")}";

    void ShowDelay() => DelayText.Text = Seconds(AppSettings.Current.CaptureDelaySeconds);

    void DelayButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = DelayButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (int seconds in AppSettings.CaptureDelayChoices)
        {
            var item = new MenuItem { Header = Seconds(seconds), IsChecked = AppSettings.Current.CaptureDelaySeconds == seconds };
            item.Click += (_, _) =>
            {
                AppSettings.Current.CaptureDelaySeconds = seconds;
                AppSettings.Current.Save();
                ShowDelay();
                Host?.ShowCaptureDelay();
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    // ---- updates ----

    bool _showingUpdates;
    CancellationTokenSource? _installing;

    void ShowUpdates()
    {
        _showingUpdates = true;
        AutoUpdateToggle.IsChecked = AppSettings.Current.CheckForUpdates;
        _showingUpdates = false;
        string version = UpdateService.CurrentText;
        AboutVersion.Text = $"Version {version}";
        if (!UpdateService.CanUpdate)
        {
            AutoUpdateToggle.IsEnabled = CheckUpdatesButton.IsEnabled = false;
            VersionText.Text = UpdateService.IsMsiInstall
                ? $"Version {version}. This SnapLain was installed from an MSI; install a newer SnapLain MSI to update it."
                : $"Version {version}. The Microsoft Store keeps this SnapLain up to date.";
            return;
        }
        VersionText.Text = $"Version {version}. Once a day, SnapLain asks GitHub whether a newer version is out, " +
                           "and offers to install it. Nothing about you or your PC is sent.";
        if (_installing is not null)
            return;
        if (UpdateService.Available is UpdateInfo update)
        {
            SetStatus(UpdateStatus, $"SnapLain {update.Version.ToString(3)} is available.", warning: false);
            InstallUpdateButton.Content = $"Download and install {update.Version.ToString(3)}";
            InstallUpdateButton.Visibility = Visibility.Visible;
        }
        else
            InstallUpdateButton.Visibility = Visibility.Collapsed;
    }

    void AutoUpdate_Changed(object sender, RoutedEventArgs e)
    {
        if (_showingUpdates)
            return;
        AppSettings.Current.CheckForUpdates = AutoUpdateToggle.IsChecked == true;
        AppSettings.Current.Save();
    }

    async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        SetStatus(UpdateStatus, "Checking…", warning: false);
        try
        {
            if (await UpdateService.CheckAsync() is null)
                SetStatus(UpdateStatus, $"You have the latest version ({UpdateService.Current.ToString(3)}).", warning: false);
        }
        catch (InvalidDataException ex)
        {
            SetStatus(UpdateStatus, $"{ex.Message} Nothing was installed.", warning: true);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or IOException)
        {
            SetStatus(UpdateStatus, "Couldn't check for updates. Check your internet connection and try again later.", warning: true);
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (UpdateService.Available is not UpdateInfo update || _installing is not null)
            return;
        _installing = new CancellationTokenSource();
        InstallUpdateButton.IsEnabled = false;
        string version = update.Version.ToString(3);
        var progress = new Progress<double>(p => SetStatus(UpdateStatus, $"Downloading SnapLain {version}…  {p:P0}", warning: false));
        try
        {
            SetStatus(UpdateStatus, $"Downloading SnapLain {version}…", warning: false);
            await UpdateService.DownloadAndStartAsync(update, progress, _installing.Token);
            SetStatus(UpdateStatus, "Starting the setup. SnapLain closes so it can be updated.", warning: false);
            Host?.ExitApplication();
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or IOException
                                       or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            SetStatus(UpdateStatus, $"The update couldn't be installed: {ex.Message}", warning: true);
        }
        finally
        {
            _installing.Dispose();
            _installing = null;
            InstallUpdateButton.IsEnabled = true;
        }
    }

    // ---- camera ----

    static string ShapeName(Capture.Recording.CameraShape shape) =>
        shape == Capture.Recording.CameraShape.Circle ? "Circle" : "Rounded corners";

    /// <summary>The camera options under the switch, showing what is chosen.</summary>
    void ShowCameraChoices()
    {
        var settings = AppSettings.Current;
        CameraOptions.Visibility = settings.RecordCamera ? Visibility.Visible : Visibility.Collapsed;
        CameraShapeText.Text = ShapeName(settings.CameraShape);
        CameraSizeText.Text = settings.CameraSize.ToString();
        CameraBackgroundText.Text = BackgroundName(settings);
        if (!settings.RecordCamera)
            return;
        var cameras = Capture.Recording.Webcam.List();
        var chosen = cameras.FirstOrDefault(c => c.Id == settings.CameraId) ?? cameras.FirstOrDefault();
        CameraDeviceText.Text = chosen?.Name ?? "No camera found";
        CameraDeviceButton.IsEnabled = cameras.Count > 1; // nothing to choose between with one camera
        CameraDetail.Text = cameras.Count == 0
            ? "No camera was found. Recordings go on without it."
            : "You in a bubble on the video. Drag it anywhere while recording; scroll on it to resize.";
        CameraDetail.Foreground = (Brush)FindResource(cameras.Count == 0 ? "SparkBrush" : "MutedBrush");
    }

    /// <summary>A menu of cameras, shapes or sizes below the button; picking one saves it.</summary>
    void CameraChoice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string kind } button)
            return;
        var settings = AppSettings.Current;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Add(string header, bool chosen, Action pick)
        {
            var item = new MenuItem { Header = header, IsChecked = chosen };
            item.Click += (_, _) =>
            {
                pick();
                SaveRecordingSettings();
                ShowCameraChoices();
            };
            menu.Items.Add(item);
        }
        switch (kind)
        {
            case "device":
                var cameras = Capture.Recording.Webcam.List();
                var current = cameras.FirstOrDefault(c => c.Id == settings.CameraId) ?? cameras.FirstOrDefault();
                foreach (var camera in cameras)
                    Add(camera.Name, camera == current, () => settings.CameraId = camera.Id);
                break;
            case "shape":
                foreach (var shape in Enum.GetValues<Capture.Recording.CameraShape>())
                    Add(ShapeName(shape), settings.CameraShape == shape, () => settings.CameraShape = shape);
                break;
            case "size":
                foreach (var size in Enum.GetValues<Capture.Recording.CameraSize>())
                    Add(size.ToString(), settings.CameraSize == size, () => settings.CameraSize = size);
                break;
            case "background":
                foreach (var item in BackgroundMenu(Window.GetWindow(this), () =>
                         {
                             SaveRecordingSettings();
                             ShowCameraChoices();
                         }))
                    menu.Items.Add(item);
                break;
        }
        menu.IsOpen = true;
    }

    static string BackgroundName(AppSettings settings) =>
        settings.CameraBackground == Capture.Recording.CameraBackground.Picture && settings.CameraBackgroundPicture is { } picture
            ? System.IO.Path.GetFileName(picture)
            : Capture.Recording.Backdrops.Name(settings.CameraBackground);

    /// <summary>
    /// The background choices, for this page and the camera bubble's right-click menu: picking one sets it in the
    /// settings and then calls <paramref name="picked"/>. "Choose a picture…" asks for one first.
    /// </summary>
    public static IEnumerable<Control> BackgroundMenu(Window? owner, Action picked)
    {
        var settings = AppSettings.Current;
        MenuItem Item(string header, Capture.Recording.CameraBackground background, string? picture = null)
        {
            var item = new MenuItem
            {
                Header = header,
                IsChecked = settings.CameraBackground == background && (picture is null || picture == settings.CameraBackgroundPicture),
            };
            item.Click += (_, _) =>
            {
                settings.CameraBackground = background;
                if (picture is not null)
                    settings.CameraBackgroundPicture = picture;
                picked();
            };
            return item;
        }
        yield return Item("No effect", Capture.Recording.CameraBackground.None);
        yield return new Separator();
        yield return Item("Blur", Capture.Recording.CameraBackground.Blur);
        yield return Item("Strong blur", Capture.Recording.CameraBackground.StrongBlur);
        yield return new Separator();
        foreach (var backdrop in new[] { Capture.Recording.CameraBackground.Studio, Capture.Recording.CameraBackground.Sunrise, Capture.Recording.CameraBackground.Ocean })
            yield return Item(Capture.Recording.Backdrops.Name(backdrop), backdrop);
        if (settings.CameraBackgroundPicture is { } current && System.IO.File.Exists(current))
            yield return Item(System.IO.Path.GetFileName(current), Capture.Recording.CameraBackground.Picture, current);
        var choose = new MenuItem { Header = "Choose a picture…" };
        choose.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Choose a background picture",
                Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp|All files|*.*",
            };
            if (dialog.ShowDialog(owner) != true)
                return;
            settings.CameraBackground = Capture.Recording.CameraBackground.Picture;
            settings.CameraBackgroundPicture = dialog.FileName;
            picked();
        };
        yield return choose;
    }

    /// <summary>Opens the chosen sources just to show their levels, while this page is on screen.</summary>
    void StartMeters()
    {
        StopMeters();
        _meterProblems = new List<string>();
        bool mic = AppSettings.Current.RecordMicrophone, sound = AppSettings.Current.RecordSystemSound;
        if (mic || sound)
        {
            _meters = new Capture.Recording.AudioMixer(mic, sound, _meterProblems, AppSettings.Current.MicrophoneId);
            _meters.Start();
            _meterTimer.Start();
        }
        ShowSourceState(mic, MicDetail, MicMeterTrack, "microphone", "Your voice");
        ShowSourceState(sound, SoundDetail, SoundMeterTrack, "system sound", "What the PC plays, such as a video or a call");
    }

    /// <summary>A missing or blocked device says so under its switch, in place of the description.</summary>
    void ShowSourceState(bool on, TextBlock detail, FrameworkElement meter, string problemKey, string description)
    {
        string? problem = on ? _meterProblems.FirstOrDefault(p => p.Contains(problemKey)) : null;
        detail.Text = problem is null ? description : $"{char.ToUpper(problem[0])}{problem[1..]}";
        detail.Foreground = (Brush)FindResource(problem is null ? "MutedBrush" : "SparkBrush");
        meter.Visibility = on && problem is null ? Visibility.Visible : Visibility.Hidden;
    }

    void StopMeters()
    {
        _meterTimer.Stop();
        _meters?.Dispose();
        _meters = null;
        _micLevel = _soundLevel = 0;
        MicMeter.Width = SoundMeter.Width = 0;
    }

    void UpdateMeters()
    {
        if (_meters is null)
            return;
        _meters.Discard();
        var (mic, sound) = _meters.TakeLevels();
        // Rise at once, fall gently, on a square-root scale so quiet speech still moves the bar.
        _micLevel = Math.Max(Math.Sqrt(mic ?? 0), _micLevel * 0.85);
        _soundLevel = Math.Max(Math.Sqrt(sound ?? 0), _soundLevel * 0.85);
        MicMeter.Width = MicMeterTrack.ActualWidth * Math.Min(1, _micLevel);
        SoundMeter.Width = SoundMeterTrack.ActualWidth * Math.Min(1, _soundLevel);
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
        var dialog = new OpenFolderDialog { Title = "Choose where SnapLain saves captures" };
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
            SetStatus(FolderStatus, $"SnapLain can't save to that folder: {ex.Message}", warning: true);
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
                "SnapLain", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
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
                ? "SnapLain will start in the notification area the next time you sign in."
                : "SnapLain won't start when you sign in.", warning: false);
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
