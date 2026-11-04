using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SnapLain.Theme;

namespace SnapLain.Editor;

/// <summary>Asks for the picture's new size: in pixels or as a percentage, keeping its proportions unless told not to.</summary>
public sealed class ResizeWindow : Window
{
    const int MaxSide = 20000;

    readonly int _width, _height;
    readonly TextBox _widthBox = new() { Width = 90, Padding = new Thickness(8, 5, 8, 5) };
    readonly TextBox _heightBox = new() { Width = 90, Padding = new Thickness(8, 5, 8, 5) };
    readonly CheckBox _keep = new() { Content = "Keep proportions", IsChecked = true, Margin = new Thickness(0, 12, 0, 0) };
    readonly TextBlock _note = new() { Margin = new Thickness(0, 10, 0, 0), FontSize = 12, TextWrapping = TextWrapping.Wrap };
    readonly Button _ok;
    bool _updating;

    public int NewWidth { get; private set; }
    public int NewHeight { get; private set; }

    public ResizeWindow(int width, int height)
    {
        _width = NewWidth = width;
        _height = NewHeight = height;
        Title = "Resize picture";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = (Brush)FindResource("BgBrush");
        Foreground = (Brush)FindResource("TextBrush");
        FontFamily = (FontFamily)FindResource("UiFont");
        FontSize = 13;
        DarkChrome.Apply(this);

        _keep.Style = (Style)FindResource("ToggleSwitch");
        _note.Foreground = (Brush)FindResource("MutedBrush");

        var sizes = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        sizes.Children.Add(Labelled("Width", _widthBox));
        sizes.Children.Add(new TextBlock { Text = "×", Margin = new Thickness(10, 22, 10, 0), Foreground = (Brush)FindResource("MutedBrush") });
        sizes.Children.Add(Labelled("Height", _heightBox));
        sizes.Children.Add(new TextBlock { Text = "px", Margin = new Thickness(8, 22, 0, 0), Foreground = (Brush)FindResource("MutedBrush") });

        var presets = new WrapPanel { Margin = new Thickness(-4, 12, 0, 0) };
        foreach (int percent in new[] { 25, 50, 75, 150, 200 })
        {
            var button = new Button { Content = $"{percent}%", Style = (Style)FindResource("GhostButton"), Padding = new Thickness(9, 4, 9, 4) };
            button.Click += (_, _) => SetSize((int)Math.Round(_width * percent / 100.0), (int)Math.Round(_height * percent / 100.0));
            presets.Children.Add(button);
        }

        _ok = new Button { Content = "Resize", Style = (Style)FindResource("AccentButton"), IsDefault = true, Padding = new Thickness(16, 6, 16, 6) };
        _ok.Click += (_, _) => { DialogResult = true; };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(14, 6, 14, 6) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        actions.Children.Add(cancel);
        actions.Children.Add(_ok);

        var panel = new StackPanel { Margin = new Thickness(20), Width = 320 };
        panel.Children.Add(new TextBlock { Text = $"Now {width} × {height} px", Foreground = (Brush)FindResource("MutedBrush") });
        panel.Children.Add(sizes);
        panel.Children.Add(_keep);
        panel.Children.Add(presets);
        panel.Children.Add(_note);
        panel.Children.Add(actions);
        Content = panel;

        _widthBox.TextChanged += (_, _) => Typed(widthChanged: true);
        _heightBox.TextChanged += (_, _) => Typed(widthChanged: false);
        _keep.Checked += (_, _) => Typed(widthChanged: true);
        SetSize(width, height);
        Loaded += (_, _) => { _widthBox.Focus(); _widthBox.SelectAll(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) DialogResult = false; };
    }

    StackPanel Labelled(string label, TextBox box)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = (Brush)FindResource("MutedBrush"), Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(box);
        return panel;
    }

    void SetSize(int width, int height)
    {
        _updating = true;
        _widthBox.Text = width.ToString(CultureInfo.CurrentCulture);
        _heightBox.Text = height.ToString(CultureInfo.CurrentCulture);
        _updating = false;
        Validate();
    }

    /// <summary>With proportions kept, typing one side works out the other.</summary>
    void Typed(bool widthChanged)
    {
        if (_updating)
            return;
        if (_keep.IsChecked == true)
        {
            _updating = true;
            if (widthChanged && Read(_widthBox) is int w)
                _heightBox.Text = Math.Max(1, (int)Math.Round((double)w * _height / _width)).ToString(CultureInfo.CurrentCulture);
            else if (!widthChanged && Read(_heightBox) is int h)
                _widthBox.Text = Math.Max(1, (int)Math.Round((double)h * _width / _height)).ToString(CultureInfo.CurrentCulture);
            _updating = false;
        }
        Validate();
    }

    static int? Read(TextBox box) =>
        int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int value) && value > 0 ? value : null;

    void Validate()
    {
        int? w = Read(_widthBox), h = Read(_heightBox);
        bool valid = w is > 0 and <= MaxSide && h is > 0 and <= MaxSide;
        _ok.IsEnabled = valid;
        if (!valid)
        {
            _note.Text = $"Enter a width and height from 1 to {MaxSide} pixels.";
            return;
        }
        NewWidth = w!.Value;
        NewHeight = h!.Value;
        double percent = 100.0 * NewWidth / _width;
        _note.Text = $"{percent:0}% of the current size. Drawn markup is merged into the picture; Ctrl+Z undoes the resize.";
    }
}
