using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace SnapLain;

/// <summary>A small modal message with a row of buttons, in SnapLain's theme (Avalonia has no message box).</summary>
public sealed class MessageDialog : Window
{
    MessageDialog(string message, string[] buttons, int defaultButton)
    {
        Title = "SnapLain";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = (IBrush)Application.Current!.FindResource("SurfaceBrush")!;
        Foreground = (IBrush)Application.Current!.FindResource("TextBrush")!;

        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 18, 0, 0) };
        for (int i = 0; i < buttons.Length; i++)
        {
            string label = buttons[i];
            var button = new Button { Content = label, MinWidth = 90, IsDefault = i == defaultButton };
            if (i == defaultButton)
                button.Classes.Add("accent");
            button.Click += (_, _) => Close(label);
            row.Children.Add(button);
        }

        var root = new StackPanel { Margin = new Thickness(20), MaxWidth = 460 };
        root.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        root.Children.Add(row);
        Content = root;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Close(null);
        };
    }

    /// <summary>Shows the message; returns the label of the button chosen, or null if the dialog was dismissed.</summary>
    public static Task<string?> ShowAsync(Window owner, string message, params string[] buttons) =>
        new MessageDialog(message, buttons.Length == 0 ? new[] { "OK" } : buttons, defaultButton: 0).ShowDialog<string?>(owner);
}
