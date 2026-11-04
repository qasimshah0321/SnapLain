using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace SnapLain.Editor;

/// <summary>Small modal prompt used by the Text tool; closes with the text, or null when cancelled.</summary>
public sealed class TextPromptWindow : Window
{
    readonly TextBox _box = new() { MinWidth = 320, Margin = new Thickness(0, 6, 0, 0) };

    public TextPromptWindow()
    {
        Title = "Add text";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = (IBrush)Application.Current!.FindResource("SurfaceBrush")!;
        Foreground = (IBrush)Application.Current!.FindResource("TextBrush")!;

        var ok = new Button { Content = "Add text", IsDefault = true, MinWidth = 90 };
        ok.Classes.Add("accent");
        ok.Click += (_, _) => Close(_box.Text?.Trim());
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90 };
        cancel.Click += (_, _) => Close(null);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = "Text", FontWeight = FontWeight.SemiBold });
        root.Children.Add(_box);
        root.Children.Add(buttons);
        Content = root;

        Opened += (_, _) => _box.Focus();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Close(null);
        };
    }
}
