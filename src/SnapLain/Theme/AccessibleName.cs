using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace SnapLain.Theme;

/// <summary>
/// Gives buttons and switches made of an icon and text a name for screen readers (Narrator says only "button"
/// otherwise): the first text inside, or the tooltip of an icon-only one. The theme's styles switch it on; a name set by
/// hand is kept.
/// </summary>
public static class AccessibleName
{
    public static readonly DependencyProperty AutoProperty = DependencyProperty.RegisterAttached(
        "Auto", typeof(bool), typeof(AccessibleName), new PropertyMetadata(false, OnAutoChanged));

    public static bool GetAuto(DependencyObject o) => (bool)o.GetValue(AutoProperty);
    public static void SetAuto(DependencyObject o, bool value) => o.SetValue(AutoProperty, value);

    static void OnAutoChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not ContentControl control)
            return;
        control.Loaded -= Name;
        if (e.NewValue is true)
            control.Loaded += Name;
    }

    static void Name(object sender, RoutedEventArgs e)
    {
        var control = (ContentControl)sender;
        if (control.Content is string || BindingOperations.IsDataBound(control, AutomationProperties.NameProperty)
            || AutomationProperties.GetName(control).Length > 0)
            return;
        // Bound rather than copied: some labels change, such as the delay on the "In 3 s" card.
        if (control.Content is DependencyObject content && FirstText(content) is TextBlock text)
            control.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(TextBlock.Text)) { Source = text });
        else if (control.ToolTip is string)
            control.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(control.ToolTip)) { Source = control });
    }

    static TextBlock? FirstText(DependencyObject o)
    {
        if (o is TextBlock { Text.Length: > 0 } text)
            return text;
        return LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>().Select(FirstText).FirstOrDefault(t => t is not null);
    }
}
