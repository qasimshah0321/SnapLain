using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SnapLain.Meetings;

/// <summary>Starting and joining meetings, one at a time, from the main window and the tray.</summary>
public static class Meetings
{
    /// <summary>Whether meetings are offered in the main window, the tray and Settings. Hidden for now; set to true to
    /// bring them back. A saved API key and personal link are kept either way.</summary>
    public static readonly bool Enabled = false;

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

    /// <summary>
    /// Opens the user's personal meeting: the same link every time (for an email signature or "call me"), made on
    /// first use. Who can get in follows Settings › Meetings › People ask to join.
    /// </summary>
    public static async Task StartPersonalAsync(MainWindow main)
    {
        if (BringBack() || _starting)
            return;
        if (MeetingKey.Get() is not { } key)
        {
            await StartAsync(main); // explains how to set up meetings
            return;
        }
        _starting = true;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var (room, isNew, noWaitingRoom) = await OpenPersonalRoomAsync(key);
            bool copied = MainWindow.TrySetClipboardText(room.Url.ToString());
            Open(new MeetingWindow(room.Url, room, main.Notify));
            main.Notify(isNew ? "Your personal meeting link is ready" : "Personal meeting open",
                noWaitingRoom ?? ((copied ? "The link is copied. " : "") + "It's the same link every time: put it in your email signature or send it to anyone."));
        }
        catch (MeetingException ex)
        {
            MessageBox.Show(ex.Message, "Couldn't open your personal meeting", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            Mouse.OverrideCursor = null;
            _starting = false;
        }
    }

    /// <summary>
    /// The personal room at Daily, made if there isn't one (or it was deleted there), and remembered in the settings.
    /// Falls back to an open room when the account can't have a waiting room, saying so in the note.
    /// </summary>
    static async Task<(MeetingRoom Room, bool IsNew, string? NoWaitingRoom)> OpenPersonalRoomAsync(string key)
    {
        var settings = Settings.AppSettings.Current;
        string? noWaitingRoom = null;
        MeetingRoom room;
        try
        {
            room = await DailyClient.OpenPersonalRoomAsync(key, settings.PersonalRoomName, settings.MeetingsAskToJoin);
        }
        catch (MeetingException ex) when (settings.MeetingsAskToJoin && ex.Refused && ex.Status != 404)
        {
            room = await DailyClient.OpenPersonalRoomAsync(key, settings.PersonalRoomName, askToJoin: false);
            noWaitingRoom = $"People with the link will join straight away: Daily didn't accept a waiting room for this account. ({ex.Message})";
        }
        bool isNew = settings.PersonalRoomName != room.Name;
        settings.PersonalRoomName = room.Name;
        settings.PersonalRoomUrl = room.Url.ToString();
        settings.Save();
        return (room, isNew, noWaitingRoom);
    }

    /// <summary>
    /// Plans a meeting for later: asks when, then makes a calendar invitation with the personal meeting link (which
    /// keeps working), opens it in the calendar app to send, and copies its text to paste in a message.
    /// </summary>
    public static async Task ScheduleAsync(MainWindow main)
    {
        if (_starting)
            return;
        if (MeetingKey.Get() is not { } key)
        {
            await StartAsync(main); // explains how to set up meetings
            return;
        }
        var dialog = new ScheduleDialog();
        if (main.IsVisible)
            dialog.Owner = main;
        else
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (dialog.ShowDialog() != true || dialog.Start is not { } start)
            return;
        _starting = true;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var (room, _, noWaitingRoom) = await OpenPersonalRoomAsync(key);
            var invite = new MeetingInvite(dialog.MeetingTitle, start, dialog.Length, room.Url);
            string file = System.IO.Path.Combine(InvitationsFolder, invite.FileName());
            System.IO.Directory.CreateDirectory(InvitationsFolder);
            System.IO.File.WriteAllText(file, invite.ToIcs($"{Guid.NewGuid():N}@snaplain", DateTimeOffset.UtcNow), new System.Text.UTF8Encoding(false));
            bool copied = MainWindow.TrySetClipboardText(invite.ToText());
            bool opened;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true });
                opened = true;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // No calendar app for .ics files: show the file to attach or import instead.
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{file}\"");
                opened = false;
            }
            main.Notify("Meeting planned",
                (opened ? "The invitation is open in your calendar: add people there to send it. " : "The invitation file is shown: attach it to an email or import it to a calendar. ")
                + (copied ? "Its text is copied too, to paste in a chat. " : "")
                + "When it's time, start your personal meeting."
                + (noWaitingRoom is null ? "" : " " + noWaitingRoom));
        }
        catch (Exception ex) when (ex is MeetingException or System.IO.IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(ex.Message, "Couldn't plan the meeting", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            Mouse.OverrideCursor = null;
            _starting = false;
        }
    }

    /// <summary>Where invitations are written, in the user's local app data.</summary>
    static string InvitationsFolder => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SnapLain", "Invitations");

    /// <summary>Retires the personal link (the old one stops working); the next personal meeting gets a new one.</summary>
    public static async Task<bool> ResetPersonalLinkAsync()
    {
        var settings = Settings.AppSettings.Current;
        if (settings.PersonalRoomName is { } name && MeetingKey.Get() is { } key)
            await DailyClient.DeleteRoomAsync(key, name);
        settings.PersonalRoomName = null;
        settings.PersonalRoomUrl = null;
        return settings.Save();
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

/// <summary>"Schedule a meeting": what it's called, the day, the time and how long.</summary>
sealed class ScheduleDialog : Window
{
    readonly TextBox _title = new() { Padding = new Thickness(8, 6, 8, 6), FontSize = 13.5, Text = "Meeting" };
    readonly Choice<DateTime> _date = new();
    readonly Choice<int> _time = new();
    readonly Choice<int> _length = new();
    readonly TextBlock _problem = new() { FontSize = 12, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };

    public ScheduleDialog()
    {
        Title = "Schedule a meeting";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = (Brush)Application.Current.FindResource("SurfaceBrush");
        Foreground = (Brush)Application.Current.FindResource("TextBrush");
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        _problem.Foreground = (Brush)Application.Current.FindResource("SparkBrush");
        var muted = (Brush)Application.Current.FindResource("MutedBrush");

        // Starts at the next whole hour today, or 9:00 tomorrow when it's late.
        var now = DateTime.Now;
        var suggested = now.Date.AddHours(now.Hour + 1);
        if (suggested.Hour >= 21 || suggested.Date != now.Date)
            suggested = now.Date.AddDays(1).AddHours(9);
        // The next 90 days: Today, Tomorrow, then each day by name and date.
        for (int days = 0; days < 90; days++)
        {
            var day = now.Date.AddDays(days);
            string name = days == 0 ? "Today" : days == 1 ? "Tomorrow" : day.ToString("ddd d MMM");
            _date.Add(name, day);
        }
        _date.Value = suggested.Date;
        for (int minutes = 0; minutes < 24 * 60; minutes += 15)
        {
            var time = DateTime.Today.AddMinutes(minutes);
            _time.Add(time.ToString("t"), minutes);
        }
        _time.Value = suggested.Hour * 60 + suggested.Minute;
        foreach (int minutes in MeetingInvite.Lengths)
            _length.Add(minutes < 60 ? $"{minutes} min" : minutes % 60 == 0 ? $"{minutes / 60} hour{(minutes == 60 ? "" : "s")}" : $"{minutes / 60.0:0.#} hours", minutes);
        _length.Value = 30;

        var make = new Button { Style = (Style)Application.Current.FindResource("AccentButton"), Content = "Make invitation", Padding = new Thickness(18, 7, 18, 7), IsDefault = true };
        make.Click += (_, _) => TryMake();
        var cancel = new Button { Style = (Style)Application.Current.FindResource("GhostButton"), Content = "Cancel", Padding = new Thickness(14, 7, 14, 7), IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(make);

        TextBlock Label(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Margin = new Thickness(0, 12, 0, 4) };
        var when = new Grid();
        when.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        when.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        when.ColumnDefinitions.Add(new ColumnDefinition());
        when.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        when.ColumnDefinitions.Add(new ColumnDefinition());
        var dateColumn = new StackPanel();
        dateColumn.Children.Add(Label("Day"));
        dateColumn.Children.Add(_date.Button);
        var timeColumn = new StackPanel();
        timeColumn.Children.Add(Label("Starts"));
        timeColumn.Children.Add(_time.Button);
        var lengthColumn = new StackPanel();
        lengthColumn.Children.Add(Label("Length"));
        lengthColumn.Children.Add(_length.Button);
        Grid.SetColumn(timeColumn, 2);
        Grid.SetColumn(lengthColumn, 4);
        when.Children.Add(dateColumn);
        when.Children.Add(timeColumn);
        when.Children.Add(lengthColumn);

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "Plan a meeting for later", FontWeight = FontWeights.SemiBold, FontSize = 14 });
        panel.Children.Add(new TextBlock
        {
            Text = "SnapLain makes a calendar invitation with your personal meeting link, which keeps working. " +
                   "It opens in your calendar to send to people; at the time, start your personal meeting.",
            Foreground = muted,
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(Label("Title"));
        panel.Children.Add(_title);
        panel.Children.Add(when);
        panel.Children.Add(_problem);
        panel.Children.Add(buttons);
        Content = panel;
        Loaded += (_, _) =>
        {
            _title.Focus();
            _title.SelectAll();
        };
    }

    public string MeetingTitle => string.IsNullOrWhiteSpace(_title.Text) ? "Meeting" : _title.Text.Trim();
    public DateTimeOffset? Start { get; private set; }
    public TimeSpan Length => TimeSpan.FromMinutes(_length.Value);

    void TryMake()
    {
        var (day, minutes) = (_date.Value, _time.Value);
        var start = new DateTimeOffset(DateTime.SpecifyKind(day.Date.AddMinutes(minutes), DateTimeKind.Local));
        if (start + Length < DateTimeOffset.Now)
        {
            _problem.Text = "That time has already gone: choose a later one.";
            return;
        }
        Start = start;
        DialogResult = true;
    }
}

/// <summary>
/// A choice from a list, as the rest of SnapLain shows one: a button with the current choice and a chevron, opening
/// a menu (scrolling when long, with the current choice in view).
/// </summary>
sealed class Choice<T> where T : notnull
{
    readonly List<(string Name, T Value)> _options = new();
    readonly TextBlock _text = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    T _value = default!;

    public Choice()
    {
        var content = new DockPanel();
        var chevron = new System.Windows.Shapes.Path
        {
            Style = (Style)Application.Current.FindResource("Icon"),
            Data = (Geometry)Application.Current.FindResource("IconChevronDown"),
            Width = 9,
            Height = 9,
            Margin = new Thickness(8, 0, 0, 0),
        };
        DockPanel.SetDock(chevron, Dock.Right);
        content.Children.Add(chevron);
        content.Children.Add(_text);
        Button = new Button
        {
            Style = (Style)Application.Current.FindResource("GhostButton"),
            Padding = new Thickness(10, 6, 10, 6),
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = content,
        };
        Button.Click += (_, _) => Open();
    }

    public Button Button { get; }

    public void Add(string name, T value) => _options.Add((name, value));

    public T Value
    {
        get => _value;
        set
        {
            _value = value;
            _text.Text = _options.FirstOrDefault(o => EqualityComparer<T>.Default.Equals(o.Value, value)).Name ?? value.ToString();
        }
    }

    void Open()
    {
        var menu = new ContextMenu { PlacementTarget = Button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, MaxHeight = 340 };
        MenuItem? current = null;
        foreach (var (name, value) in _options)
        {
            var item = new MenuItem { Header = name, IsChecked = EqualityComparer<T>.Default.Equals(value, _value) };
            item.Click += (_, _) => Value = value;
            menu.Items.Add(item);
            if (item.IsChecked)
                current = item;
        }
        menu.Opened += (_, _) => current?.BringIntoView();
        menu.IsOpen = true;
    }
}
