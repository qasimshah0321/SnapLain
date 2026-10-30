using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

namespace Pixora;

/// <summary>
/// The menu-bar icon that keeps Pixora reachable while its window is closed. Its menu holds the capture
/// modes, the window, the screenshot folder, Settings and Quit.
/// </summary>
sealed class AppTray : IDisposable
{
    readonly TrayIcon _icon;
    readonly NativeMenuItem _captureItem;

    public AppTray(MainWindow main)
    {
        _captureItem = Item("Capture", main.CaptureRegion);
        var menu = new NativeMenu();
        foreach (var item in new NativeMenuItemBase[]
                 {
                     _captureItem,
                     Item("Fullscreen", main.CaptureFullscreen),
                     Item("Capture in 3 seconds", main.CaptureDelayed),
                     new NativeMenuItemSeparator(),
                     Item("Open Pixora", () => main.ShowFromTray()),
                     Item("Open screenshots folder", main.OpenCaptureFolder),
                     Item("Settings…", () => main.ShowFromTray(settings: true)),
                     new NativeMenuItemSeparator(),
                     Item("Quit Pixora", main.ExitApplication),
                 })
            menu.Items.Add(item);

        _icon = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://Pixora/Assets/mark.png"))),
            ToolTipText = "Pixora",
            Menu = menu,
            IsVisible = true,
        };
        // Windows (UI work) has a click; on macOS a click opens the menu.
        _icon.Clicked += (_, _) => main.ShowFromTray();
        TrayIcon.SetIcons(Application.Current!, new TrayIcons { _icon });
    }

    /// <summary>Shows the shortcut in the hover text and on the menu's Capture item.</summary>
    public void SetHotkey(string? shortcut)
    {
        _icon.ToolTipText = shortcut is null ? "Pixora" : $"Pixora — {shortcut} to capture";
        _captureItem.Header = shortcut is null ? "Capture" : $"Capture  ({shortcut})";
    }

    public void Dispose()
    {
        _icon.IsVisible = false;
        _icon.Dispose();
    }

    static NativeMenuItem Item(string header, Action action)
    {
        var item = new NativeMenuItem(header);
        item.Click += (_, _) => action();
        return item;
    }
}
