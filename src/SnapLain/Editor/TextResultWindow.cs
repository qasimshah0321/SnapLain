using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SnapLain.Theme;

namespace SnapLain.Editor;

/// <summary>
/// Shows the text read from a picture, already copied, so it can be checked, corrected or partly copied.
/// </summary>
public sealed class TextResultWindow : Window
{
    public TextResultWindow(string text, bool copied = true)
    {
        Title = "Copied text — SnapLain";
        Width = 520;
        Height = 440;
        MinWidth = 320;
        MinHeight = 220;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = (Brush)FindResource("BgBrush");
        Foreground = (Brush)FindResource("TextBrush");
        FontFamily = (FontFamily)FindResource("UiFont");
        FontSize = 13;
        DarkChrome.Apply(this);

        var box = new TextBox
        {
            Text = text, AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(10, 8, 10, 8),
            FontSize = 13.5, VerticalContentAlignment = VerticalAlignment.Top,
        };
        var status = new TextBlock
        {
            Text = copied
                ? "Copied to the clipboard. Edit it here if something was misread, or select part of it."
                : "Another program had the clipboard open, so nothing was copied yet. Press Copy to copy it.",
            Foreground = (Brush)FindResource("MutedBrush"), FontSize = 12, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var copy = new Button { Content = "Copy", Style = (Style)FindResource("AccentButton"), Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(12, 0, 0, 0) };
        copy.Click += (_, _) =>
        {
            string selected = box.SelectionLength > 0 ? box.SelectedText : box.Text;
            try
            {
                if (selected.Length > 0)
                    Clipboard.SetText(selected);
                status.Text = box.SelectionLength > 0 ? "The selected text was copied." : "All the text was copied.";
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                status.Text = "Another program has the clipboard open. Press Copy again in a moment.";
            }
        };
        var close = new Button { Content = "Close", IsCancel = true, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(8, 0, 0, 0) };
        close.Click += (_, _) => Close();

        var bar = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(copy);
        buttons.Children.Add(close);
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        bar.Children.Add(status);

        var layout = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(bar, Dock.Bottom);
        layout.Children.Add(bar);
        layout.Children.Add(box);
        Content = layout;
        Loaded += (_, _) => box.Focus();
    }
}
