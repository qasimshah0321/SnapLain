using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SnapLain.Meetings;

/// <summary>Starting and joining meetings, one at a time, from the main window and the tray.</summary>
public static class Meetings
{
    static MeetingWindow? _open;
    static bool _starting;

    /// <summary>Makes a room, copies its link to send to people, and opens the meeting.</summary>
    public static async Task StartAsync(MainWindow main)
    {
        if (BringBack() || _starting)
            return;
        if (MeetingKey.Get() is not { } key)
        {
            var answer = MessageBox.Show(main.IsVisible ? main : null!,
                "Meetings run on Daily (daily.co), with your own free account.\n\n" +
                "1. Sign up at dashboard.daily.co\n2. Open Developers and copy the API key\n3. Paste it in SnapLain › Settings › Meetings\n\nOpen Settings now?",
                "Start a meeting", MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (answer == MessageBoxResult.Yes)
                main.ShowFromTray(settings: true);
            return;
        }
        _starting = true;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            bool askToJoin = Settings.AppSettings.Current.MeetingsAskToJoin;
            string? noWaitingRoom = null;
            MeetingRoom room;
            try
            {
                room = await DailyClient.CreateRoomAsync(key, askToJoin);
            }
            catch (MeetingException ex) when (askToJoin && ex.Refused)
            {
                // Some Daily plans don't include waiting rooms: start an open meeting and say so.
                room = await DailyClient.CreateRoomAsync(key, askToJoin: false);
                noWaitingRoom = $"People with the link will join straight away: Daily didn't accept a waiting room for this account. ({ex.Message})";
            }
            bool copied = MainWindow.TrySetClipboardText(room.Url.ToString());
            Open(new MeetingWindow(room.Url, room, main.Notify));
            main.Notify("Meeting started", noWaitingRoom ?? (copied
                ? room.Access == RoomAccess.AskToJoin
                    ? "The invite link is copied: paste it to the people you want in. They ask to join, and you let them in."
                    : "The invite link is copied: paste it to the people you want in the meeting."
                : "Use Invite at the top of the meeting to copy the link."));
        }
        catch (MeetingException ex)
        {
            MessageBox.Show(ex.Message, "Couldn't start the meeting", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            Mouse.OverrideCursor = null;
            _starting = false;
        }
    }

    /// <summary>Asks for a meeting link (filled in from the clipboard when it holds one) and joins it.</summary>
    public static void Join(MainWindow main)
    {
        if (BringBack())
            return;
        var dialog = new JoinDialog();
        if (main.IsVisible)
            dialog.Owner = main;
        else
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (dialog.ShowDialog() == true && dialog.Link is { } link)
            Open(new MeetingWindow(link, null, main.Notify));
    }

    static void Open(MeetingWindow window)
    {
        _open = window;
        window.Closed += (_, _) =>
        {
            if (_open == window)
                _open = null;
        };
        window.Show();
        window.Activate();
    }

    /// <summary>A meeting is already open: show it instead of starting another.</summary>
    static bool BringBack()
    {
        if (_open is null)
            return false;
        if (_open.WindowState == WindowState.Minimized)
            _open.WindowState = WindowState.Normal;
        _open.Activate();
        return true;
    }

    /// <summary>The meeting link in <paramref name="text"/>, or null if it isn't one.</summary>
    public static Uri? ParseLink(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (!text.Contains("://"))
            text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var link) && DailyClient.IsDailyLink(link) && link.AbsolutePath.Length > 1 ? link : null;
    }
}

/// <summary>"Join a meeting": paste the link someone sent.</summary>
sealed class JoinDialog : Window
{
    readonly TextBox _input = new() { Padding = new Thickness(8, 6, 8, 6), FontSize = 13.5 };
    readonly TextBlock _problem = new() { FontSize = 12, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
    readonly Button _join;

    public JoinDialog()
    {
        Title = "Join a meeting";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = (Brush)Application.Current.FindResource("SurfaceBrush");
        Foreground = (Brush)Application.Current.FindResource("TextBrush");
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        _problem.Foreground = (Brush)Application.Current.FindResource("SparkBrush");

        _join = new Button { Style = (Style)Application.Current.FindResource("AccentButton"), Content = "Join", Padding = new Thickness(18, 7, 18, 7), IsDefault = true };
        _join.Click += (_, _) => TryJoin();
        var cancel = new Button { Style = (Style)Application.Current.FindResource("GhostButton"), Content = "Cancel", Padding = new Thickness(14, 7, 14, 7), IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(_join);

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "Paste the meeting link you were sent", FontWeight = FontWeights.SemiBold, FontSize = 14 });
        panel.Children.Add(new TextBlock
        {
            Text = "For example https://yourteam.daily.co/snaplain-1a2b3c. You can also open the link in any browser.",
            Foreground = (Brush)Application.Current.FindResource("MutedBrush"),
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 10),
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(_input);
        panel.Children.Add(_problem);
        panel.Children.Add(buttons);
        Content = panel;

        try
        {
            if (Clipboard.ContainsText() && Meetings.ParseLink(Clipboard.GetText()) is { } fromClipboard)
                _input.Text = fromClipboard.ToString();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
        }
        Loaded += (_, _) =>
        {
            _input.Focus();
            _input.SelectAll();
        };
    }

    public Uri? Link { get; private set; }

    void TryJoin()
    {
        Link = Meetings.ParseLink(_input.Text);
        if (Link is null)
        {
            _problem.Text = "That isn't a meeting link. It should look like https://name.daily.co/room.";
            return;
        }
        DialogResult = true;
    }
}
