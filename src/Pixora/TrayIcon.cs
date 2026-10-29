using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Shapes;
using Forms = System.Windows.Forms;
using static Pixora.Native.NativeMethods;

namespace Pixora;

/// <summary>
/// The notification-area icon that keeps Pixora reachable while its window is closed.
/// Left-click opens the main window; right-click shows the capture menu.
/// </summary>
sealed class TrayIcon : IDisposable
{
    readonly MainWindow _main;
    readonly Forms.NotifyIcon _icon;
    readonly ContextMenu _menu;
    readonly MenuItem _captureItem;

    public TrayIcon(MainWindow main)
    {
        _main = main;
        _captureItem = Item("Capture", "IconCapture", main.CaptureRegion);
        _menu = new ContextMenu
        {
            Placement = PlacementMode.MousePoint,
            Items =
            {
                _captureItem,
                Item("Scrolling capture", "IconScroll", main.CaptureScrolling),
                Item("Fullscreen", "IconFullscreen", main.CaptureFullscreen),
                Item("Capture in 3 seconds", "IconTimer", main.CaptureDelayed),
                new Separator(),
                Item("Open Pixora", "IconImage", () => main.ShowFromTray()),
                Item("Open screenshots folder", "IconFolder", main.OpenCaptureFolder),
                Item("Settings", "IconSettings", () => main.ShowFromTray(settings: true)),
                new Separator(),
                Item("Exit Pixora", "IconPower", main.ExitApplication),
            },
        };
        // A tray menu only closes on an outside click if its window is in the foreground.
        _menu.Opened += (_, _) =>
        {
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

    /// <summary>Shows the shortcut in the hover text and on the menu's Capture item.</summary>
    public void SetHotkey(string? shortcut)
    {
        _icon.Text = shortcut is null ? "Pixora" : $"Pixora — {shortcut} to capture";
        _captureItem.InputGestureText = shortcut ?? "";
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
        var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Pixora;component/Assets/pixora.ico"));
        using var stream = resource.Stream;
        return new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
    }
}
