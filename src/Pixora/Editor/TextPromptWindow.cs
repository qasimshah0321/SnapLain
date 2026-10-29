using System.Windows;
using System.Windows.Controls;
using Pixora.Theme;

namespace Pixora.Editor;

/// <summary>Small modal prompt used by the Text tool.</summary>
public sealed class TextPromptWindow : Window
{
    readonly TextBox _box = new() { MinWidth = 320, Margin = new Thickness(0, 6, 0, 0) };

    public TextPromptWindow()
    {
        Title = "Add text";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = (System.Windows.Media.Brush)FindResource("SurfaceBrush");
        Foreground = (System.Windows.Media.Brush)FindResource("TextBrush");
        FontFamily = (System.Windows.Media.FontFamily)FindResource("UiFont");
        DarkChrome.Apply(this);

        var ok = new Button { Content = "Add text", IsDefault = true, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0), Style = (Style)FindResource("AccentButton") };
        ok.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90 };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = "Text", FontWeight = FontWeights.SemiBold });
        root.Children.Add(_box);
        root.Children.Add(buttons);
        Content = root;

        Loaded += (_, _) => _box.Focus();
    }

    public string Text => _box.Text.Trim();
}
