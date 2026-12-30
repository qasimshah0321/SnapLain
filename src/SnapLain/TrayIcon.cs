using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Shapes;
using Forms = System.Windows.Forms;
using static SnapLain.Native.NativeMethods;

namespace SnapLain;

/// <summary>
/// The notification-area icon that keeps SnapLain reachable while its window is closed.
/// Left-click opens the main window; right-click shows the capture menu.
/// </summary>
sealed class TrayIcon : IDisposable
{
    readonly MainWindow _main;
    readonly Forms.NotifyIcon _icon;
    readonly ContextMenu _menu;
    readonly MenuItem _captureItem;
    readonly MenuItem _recordItem;
    readonly MenuItem _delayedItem;
    readonly MenuItem _repeatItem;
    static readonly string Name = $"SnapLain {Settings.UpdateService.CurrentText}";
    string _hoverText = Name;

    public TrayIcon(MainWindow main)
    {
        _main = main;
        _captureItem = Item("Capture", "IconCapture", main.CaptureRegion);
        _repeatItem = Item("Capture the same area again", "IconRepeat", main.CaptureLastRegion);
        _recordItem = Item("Record screen", "IconRecord", main.RecordScreen);
        _delayedItem = Item("Capture in 3 seconds", "IconTimer", main.CaptureDelayed);
        _menu = new ContextMenu
        {
            Placement = PlacementMode.MousePoint,
            Items =
            {
                _captureItem,
                _repeatItem,
                Item("Scrolling capture", "IconScroll", main.CaptureScrolling),
                Item("Copy text from screen", "IconOcr", main.CaptureText),
                Item("Capture and pin on top", "IconPin", main.CapturePin),
                Item("Fullscreen", "IconFullscreen", main.CaptureFullscreen),
                _delayedItem,
                _recordItem,
                Item("Record the camera only", "IconCamera", main.RecordCameraOnly),
                Item("Record sound only", "IconMic", main.RecordSoundOnly),
                new Separator(),
                Item("Open SnapLain", "IconImage", () => main.ShowFromTray()),
                Item("Open screenshots folder", "IconFolder", main.OpenCaptureFolder),
                Item("Settings", "IconSettings", () => main.ShowFromTray(settings: true)),
                new Separator(),
                Item("Exit SnapLain", "IconPower", main.ExitApplication),
            },
        };
        if (Meetings.Meetings.Enabled)
        {
            int at = _menu.Items.IndexOf(_menu.Items.OfType<Separator>().First());
            _menu.Items.Insert(at++, Item("Start a meeting", "IconCamera", main.StartMeeting));
            _menu.Items.Insert(at++, Item("Start my personal meeting", "IconLink", main.StartPersonalMeeting));
            _menu.Items.Insert(at++, Item("Schedule a meeting…", "IconCalendar", main.ScheduleMeeting));
            _menu.Items.Insert(at, Item("Join a meeting…", "IconChat", main.JoinMeeting));
        }
        // A tray menu only closes on an outside click if its window is in the foreground.
        _menu.Opened += (_, _) =>
        {
            int delay = Settings.AppSettings.Current.CaptureDelaySeconds;
            _delayedItem.Header = $"Capture in {delay} second{(delay == 1 ? "" : "s")}";
            _repeatItem.IsEnabled = Capture.CaptureService.LastArea is not null;
            if (PresentationSource.FromVisual(_menu) is HwndSource source)
                SetForegroundWindow(source.Handle);
        };

        _icon = new Forms.NotifyIcon { Icon = LoadIcon(), Visible = true };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                _main.ShowFromTray();
            else if (e.Button == Forms.MouseButtons.Right)
                _menu.IsOpen = true;
        };
        _icon.BalloonTipClicked += (_, _) => _main.ShowFromTray();
    }

    /// <summary>Shows the shortcuts in the hover text and on the menu's Capture and Record items.</summary>
    public void SetHotkey(string? capture, string? record)
    {
        _icon.Text = _hoverText = capture is null ? Name : $"{Name} — {capture} to capture";
        _captureItem.InputGestureText = capture ?? "";
        _recordItem.InputGestureText = record ?? "";
    }

    /// <summary>While recording, the Record item becomes Stop recording.</summary>
    public void SetRecording(bool recording)
    {
        _recordItem.Header = recording ? "Stop recording" : "Record screen";
        ((Path)_recordItem.Icon).Data = (System.Windows.Media.Geometry)Application.Current.FindResource(recording ? "IconStop" : "IconRecord");
        _icon.Text = recording ? $"{Name} — recording" : _hoverText;
    }

    public void ShowNotification(string title, string text) =>
        _icon.ShowBalloonTip(5000, title, text, Forms.ToolTipIcon.None);

    public void Dispose()
    {
        _menu.IsOpen = false;
        _icon.Visible = false; // removes the icon now rather than when Explorer next repaints the tray
        _icon.Dispose();
    }

    static MenuItem Item(string header, string icon, Action action)
    {
        var glyph = new Path
        {
            Style = (Style)Application.Current.FindResource("Icon"),
            Data = (System.Windows.Media.Geometry)Application.Current.FindResource(icon),
            Width = 16,
            Height = 16,
        };
        var item = new MenuItem { Header = header, Icon = glyph };
        glyph.SetBinding(Shape.StrokeProperty, new Binding(nameof(MenuItem.Foreground)) { Source = item });
        item.Click += (_, _) => action();
        return item;
    }

    static System.Drawing.Icon LoadIcon()
    {
        var resource = Application.GetResourceStream(new Uri("pack://application:,,,/SnapLain;component/Assets/snaplain.ico"));
        using var stream = resource.Stream;
        return new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
    }
}
