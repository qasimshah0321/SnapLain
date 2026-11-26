using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SnapLain.Capture.Recording;
using SnapLain.IO;
using SnapLain.Settings;

namespace SnapLain.Meetings;

/// <summary>
/// A meeting in SnapLain. A header shows what's going on at a glance (live with its running time, how many people
/// are in, recording) and holds the actions: Invite (link, ready-made invitation, email), Chat (with unread
/// count), People, Record, and Leave or End meeting. Below it is the call itself: Daily's call page in SnapLain's
/// colours (Web/call.html with daily-js), where cameras, microphones and screen sharing are controlled.
/// Recording uses SnapLain's own recorder on the call area; everyone in the meeting is told in the chat.
/// </summary>
public sealed class MeetingWindow : Window
{
    const string PageHost = "meeting.snaplain.example"; // served from the app folder, never from the internet

    static readonly Brush Live = Frozen(0x30, 0xA4, 0x6C), Waiting = Frozen(0xFC, 0xAA, 0x20), Problem = Frozen(0xE5, 0x48, 0x4D),
        Idle = Frozen(0x6B, 0x71, 0x90), RecordRed = Frozen(0xE5, 0x48, 0x4D), RecordSoft = Frozen(0x33, 0xE5, 0x48, 0x4D);

    const string PeopleIcon = "M9,11 A3.6,3.6 0 1 0 9,3.8 A3.6,3.6 0 1 0 9,11 Z M2.5,20 V19 A6.5,6.5 0 0 1 15.5,19 V20 M16,4 A3.4,3.4 0 0 1 16,10.8 M21.5,20 V19 A5.5,5.5 0 0 0 18,14";
    const string LinkIcon = "M10,14 A4.5,4.5 0 0 0 16.4,14 L19.4,11 A4.5,4.5 0 0 0 13,4.6 L11.6,6 M14,10 A4.5,4.5 0 0 0 7.6,10 L4.6,13 A4.5,4.5 0 0 0 11,19.4 L12.4,18";
    const string LeaveIcon = "M9,20 H5.5 A1.5,1.5 0 0 1 4,18.5 V5.5 A1.5,1.5 0 0 1 5.5,4 H9 M15.5,16.5 L20,12 L15.5,7.5 M20,12 H9";

    readonly Uri _link;
    readonly MeetingRoom? _hosted; // null when joining someone else's meeting
    readonly Action<string, string> _notify;
    readonly WebView2 _web = new();
    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };

    // Header pieces that change.
    readonly Ellipse _statusDot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _statusText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
    readonly Border _peopleChip;
    readonly TextBlock _peopleText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) };
    readonly Border _recordChip;
    readonly TextBlock _recordChipText = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) };
    readonly TextBlock _expiryText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    readonly Button _invite, _chat, _people, _record, _end;
    readonly Border _chatBadge;
    readonly TextBlock _chatBadgeText = new() { FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock _recordLabel = new() { Text = "Record", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 0, 0) };
    readonly Ellipse _recordDot = new() { Width = 10, Height = 10, Fill = RecordRed, VerticalAlignment = VerticalAlignment.Center };
    readonly List<TextBlock> _labels = []; // button labels, hidden when the window is narrow
    readonly Popup _invitePopup;
    const double InviteWidth = 380;

    DateTime? _joinedAt;
    bool _expiryWarned;
    ScreenRecorder? _recorder;
    bool _ending;
    TaskCompletionSource? _left;

    /// <param name="hosted">The room this user made (and can end for everyone); null to join <paramref name="link"/>.</param>
    public MeetingWindow(Uri link, MeetingRoom? hosted, Action<string, string> notify)
    {
        _link = link;
        _hosted = hosted;
        _notify = notify;
        Title = hosted is null ? $"Meeting on {link.Host} — SnapLain" : "Your meeting — SnapLain";
        Width = 1240;
        Height = 800;
        MinWidth = 760;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Res<Brush>("BgBrush");
        Foreground = Res<Brush>("TextBrush");
        FontFamily = Res<FontFamily>("UiFont");
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/SnapLain;component/Assets/snaplain.ico"));

        // ---- left: what this is and how it's going ----
        var tile = new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(10), Background = Res<Brush>("BrandGradient"),
            Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = IconShape(Res<Geometry>("IconCamera"), 18, Brushes.White),
        };
        var name = new TextBlock
        {
            Text = hosted is null ? "Meeting" : "Your meeting",
            FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var status = Chip(Res<Brush>("Surface2Brush"), _statusDot, _statusText);
        _peopleChip = Chip(Res<Brush>("Surface2Brush"), IconShape(PeopleIcon, 13, Res<Brush>("MutedBrush")), _peopleText);
        _peopleChip.Visibility = Visibility.Collapsed;
        _peopleChip.ToolTip = "People in the meeting, including you";
        _recordChip = Chip(RecordRed, new Ellipse { Width = 7, Height = 7, Fill = Brushes.White, VerticalAlignment = VerticalAlignment.Center }, _recordChipText);
        _recordChip.Visibility = Visibility.Collapsed;
        _recordChip.ToolTip = "This meeting is being recorded on this PC";
        _expiryText.Foreground = Res<Brush>("FaintBrush");
        _expiryText.Margin = new Thickness(4, 0, 0, 0);
        var chips = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        chips.Children.Add(status);
        chips.Children.Add(_peopleChip);
        chips.Children.Add(_recordChip);
        chips.Children.Add(_expiryText);
        var identityText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        identityText.Children.Add(name);
        identityText.Children.Add(chips);
        var identity = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        identity.Children.Add(tile);
        identity.Children.Add(identityText);

        // ---- right: actions ----
        _invite = LabeledButton("Invite", IconShape(LinkIcon, 15, Brushes.White), "AccentButton");
        _invite.ToolTip = "Invite people: copy the link or a ready-made invitation";
        _invitePopup = BuildInvitePopup();
        _invite.Click += (_, _) =>
        {
            // Under the Invite button, right edges lined up (the panel's shadow margin is 12 on each side).
            _invitePopup.PlacementTarget = _invite;
            _invitePopup.HorizontalOffset = _invite.ActualWidth - InviteWidth - 12;
            _invitePopup.IsOpen = !_invitePopup.IsOpen;
        };

        _chat = LabeledButton("Chat", IconShape(Res<Geometry>("IconChat"), 15, null), "GhostButton");
        _chat.ToolTip = "Open or close the meeting chat. Messages go to everyone in the meeting.";
        _chatBadge = new Border
        {
            Background = RecordRed, CornerRadius = new CornerRadius(8), MinWidth = 16, Height = 16, Padding = new Thickness(4, 0, 4, 0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -8, -15, 0), Child = _chatBadgeText, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        };
        ((Grid)_chat.Content).Children.Add(_chatBadge);
        _chat.Click += (_, _) => Post(new { cmd = "sidebar", view = "chat" });

        _people = LabeledButton("People", IconShape(PeopleIcon, 15, null), "GhostButton");
        _people.ToolTip = "See who's in the meeting";
        _people.Click += (_, _) => Post(new { cmd = "sidebar", view = "people" });

        var recordContent = new StackPanel { Orientation = Orientation.Horizontal };
        recordContent.Children.Add(_recordDot);
        recordContent.Children.Add(_recordLabel);
        _record = new Button
        {
            Style = Res<Style>("GhostButton"), Content = recordContent, Padding = new Thickness(11, 7, 12, 7),
            Margin = new Thickness(4, 0, 0, 0), BorderThickness = new Thickness(1), BorderBrush = Res<Brush>("BorderBrush"),
            FontWeight = FontWeights.SemiBold,
        };
        _record.Click += (_, _) => ToggleRecording();

        _end = LabeledButton(hosted is null ? "Leave" : "End", IconShape(LeaveIcon, 15, Brushes.White), "RecordActionButton");
        _end.Margin = new Thickness(10, 0, 0, 0);
        _end.Padding = new Thickness(13, 7, 14, 7);
        _end.ToolTip = hosted is null ? "Leave the meeting" : "Leave, or end the meeting for everyone";
        _end.Click += async (_, _) => await EndAsync();

        var divider = new Border { Width = 1, Height = 24, Background = Res<Brush>("BorderBrush"), Margin = new Thickness(8, 0, 4, 0) };
        _invite.Margin = new Thickness(0, 0, 4, 0);
        _chat.Margin = _people.Margin = new Thickness(6, 0, 0, 0);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var element in new UIElement[] { _invite, _chat, _people, divider, _record, _end })
            actions.Children.Add(element);

        var header = new DockPanel { Margin = new Thickness(16, 10, 14, 10), LastChildFill = true };
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        header.Children.Add(identity);

        var top = new Border
        {
            Background = Res<Brush>("SurfaceBrush"), BorderBrush = Res<Brush>("BorderBrush"), BorderThickness = new Thickness(0, 0, 0, 1), Child = header,
        };
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(_web);
        Content = root;

        SetStatus(Idle, "Connecting…");
        ShowRecordingState();
        SetCallControls(false);
        _clock.Tick += (_, _) => Tick();
        _clock.Start();
        SizeChanged += (_, _) => FitHeader();
        Loaded += async (_, _) => await OpenAsync();
    }

    public Uri Link => _link;

    // ---- building blocks ----

    static T Res<T>(string key) => (T)Application.Current.FindResource(key);

    static SolidColorBrush Frozen(byte r, byte g, byte b) => Frozen(0xFF, r, g, b);
    static SolidColorBrush Frozen(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    static Path IconShape(Geometry data, double size, Brush? stroke)
    {
        var path = new Path { Style = Res<Style>("Icon"), Data = data, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        if (stroke is not null)
            path.Stroke = stroke;
        return path;
    }

    static Path IconShape(string data, double size, Brush? stroke) => IconShape(Geometry.Parse(data), size, stroke);

    static Border Chip(Brush background, UIElement mark, TextBlock text) =>
        new()
        {
            Background = background, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 9, 3), Margin = new Thickness(0, 0, 6, 0),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { mark, text } },
        };

    /// <summary>A button with an icon and a label (the label hides when the window is narrow); content is a Grid so a badge can sit on it.</summary>
    Button LabeledButton(string label, UIElement icon, string style)
    {
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 0, 0), FontWeight = FontWeights.SemiBold };
        _labels.Add(text);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, text } };
        return new Button { Style = Res<Style>(style), Content = new Grid { Children = { row } }, Padding = new Thickness(11, 7, 12, 7) };
    }

    void FitHeader()
    {
        bool roomy = ActualWidth >= 1060;
        foreach (var label in _labels)
            label.Visibility = roomy ? Visibility.Visible : Visibility.Collapsed;
        _expiryText.Visibility = ActualWidth >= 900 && _hosted is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    Popup BuildInvitePopup()
    {
        var linkBox = new TextBox { Text = _link.ToString(), IsReadOnly = true, IsReadOnlyCaretVisible = false, FontSize = 12.5, VerticalContentAlignment = VerticalAlignment.Center };
        linkBox.GotKeyboardFocus += (_, _) => linkBox.SelectAll();
        var copyLink = new Button { Style = Res<Style>("AccentButton"), Content = "Copy link", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(8, 0, 0, 0), FontWeight = FontWeights.SemiBold };
        var linkRow = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(copyLink, Dock.Right);
        linkRow.Children.Add(copyLink);
        linkRow.Children.Add(linkBox);

        Button Secondary(string text, Geometry icon)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(IconShape(icon, 14, null));
            row.Children.Add(new TextBlock { Text = text, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            return new Button
            {
                Style = Res<Style>("GhostButton"), Content = row, Padding = new Thickness(10, 6, 12, 6), Margin = new Thickness(0, 0, 6, 0),
                BorderThickness = new Thickness(1), BorderBrush = Res<Brush>("BorderBrush"),
            };
        }
        var copyInvitation = Secondary("Copy invitation", Res<Geometry>("IconCopy"));
        copyInvitation.ToolTip = "Copy a short invitation with the link, ready to paste into an email, Teams or WhatsApp";
        var email = Secondary("Email", Res<Geometry>("IconMail"));
        email.ToolTip = "Write the invitation in your email app";
        var more = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        more.Children.Add(copyInvitation);
        more.Children.Add(email);

        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = "Invite people", FontSize = 14, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = "Anyone with the link can join from a browser on a computer or phone. They don't need SnapLain or an account.",
            Foreground = Res<Brush>("MutedBrush"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0),
        });
        panel.Children.Add(linkRow);
        panel.Children.Add(more);
        if (_hosted is not null)
            panel.Children.Add(new TextBlock
            {
                Text = $"The link works until {_hosted.Expires.ToLocalTime():t}, or until you end the meeting.",
                Foreground = Res<Brush>("FaintBrush"), FontSize = 11.5, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap,
            });

        var popup = new Popup
        {
            Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade,
            Child = new Border
            {
                Width = InviteWidth, Background = Res<Brush>("Surface2Brush"), BorderBrush = Res<Brush>("BorderBrush"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 14, 16, 16), Margin = new Thickness(12, 8, 12, 16),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.45 },
                Child = panel,
            },
        };
        popup.Opened += (_, _) => copyLink.Focus();
        copyLink.Click += (_, _) =>
        {
            Copy(_link.ToString(), "Link copied. Paste it to the people you want to invite.");
            popup.IsOpen = false;
        };
        copyInvitation.Click += (_, _) =>
        {
            Copy(Invitation(), "Invitation copied. Paste it into an email or chat.");
            popup.IsOpen = false;
        };
        email.Click += (_, _) =>
        {
            popup.IsOpen = false;
            OpenExternal($"mailto:?subject={Uri.EscapeDataString("Join my meeting")}&body={Uri.EscapeDataString(Invitation())}");
        };
        return popup;
    }

    string Invitation()
    {
        var text = new System.Text.StringBuilder();
        text.AppendLine("You're invited to a meeting.");
        text.AppendLine();
        text.AppendLine($"Join: {_link}");
        text.AppendLine();
        text.AppendLine("Open the link in Chrome, Edge, Safari or Firefox, on a computer or phone. Nothing to install.");
        if (_hosted is not null)
            text.AppendLine($"The link works until {_hosted.Expires.ToLocalTime():t} on {_hosted.Expires.ToLocalTime():d}.");
        return text.ToString();
    }

    void Copy(string text, string done)
    {
        if (MainWindow.TrySetClipboardText(text))
            Toast(done);
        else
            Toast("The clipboard is busy. Try again.", warn: true);
    }

    static void OpenExternal(string target)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }

    // ---- state shown in the header ----

    void SetStatus(Brush dot, string text)
    {
        _statusDot.Fill = dot;
        _statusText.Text = text;
    }

    void SetCallControls(bool inCall)
    {
        _chat.IsEnabled = _people.IsEnabled = inCall;
        _record.IsEnabled = inCall || _recorder is not null;
        if (_recorder is null)
            _record.ToolTip = inCall
                ? "Record the meeting to an MP4 in your captures: the call, your voice and everyone else's.\nEveryone in the meeting is told in the chat."
                : "Recording is available once you've joined the call";
    }

    void Tick()
    {
        if (_joinedAt is { } joined && !_ending)
            SetStatus(Live, "Live · " + Clock(DateTime.Now - joined));
        if (_recorder is { } recorder)
        {
            string time = Clock(recorder.Elapsed);
            _recordChipText.Text = "REC " + time;
            _recordLabel.Text = "Stop " + time;
            _recordDot.Opacity = _recordDot.Opacity > 0.5 ? 0.35 : 1;
        }
        if (_hosted is not null)
        {
            var left = _hosted.Expires - DateTimeOffset.UtcNow;
            _expiryText.Text = left > TimeSpan.Zero ? $"Ends by {_hosted.Expires.ToLocalTime():t}" : "";
            if (!_expiryWarned && left <= TimeSpan.FromMinutes(10) && left > TimeSpan.Zero)
            {
                _expiryWarned = true;
                Toast($"This meeting ends in {Math.Ceiling(left.TotalMinutes)} minutes, at {_hosted.Expires.ToLocalTime():t}.", warn: true);
            }
        }
    }

    static string Clock(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";

    void ShowRecordingState()
    {
        bool on = _recorder is not null;
        _recordChip.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _record.Background = on ? RecordSoft : Brushes.Transparent;
        _record.BorderBrush = on ? RecordRed : Res<Brush>("BorderBrush");
        _record.Foreground = on ? Res<Brush>("TextBrush") : Res<Brush>("MutedBrush");
        _recordDot.Opacity = 1;
        if (!on)
            _recordLabel.Text = "Record";
        else
            _record.ToolTip = "Stop recording and save the video";
    }

    void ShowUnread(int count)
    {
        _chatBadgeText.Text = count > 9 ? "9+" : count.ToString();
        _chatBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShowSidebar(string? view)
    {
        Highlight(_chat, view == "chat");
        Highlight(_people, view == "people");
    }

    void Highlight(Button button, bool on)
    {
        button.Background = on ? Res<Brush>("AccentSoftBrush") : Brushes.Transparent;
        button.Foreground = on ? Res<Brush>("TextBrush") : Res<Brush>("MutedBrush");
    }

    // ---- the call page ----

    async Task OpenAsync()
    {
        try
        {
            string data = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SnapLain", "WebView2");
            var environment = await CoreWebView2Environment.CreateAsync(null, data);
            await _web.EnsureCoreWebView2Async(environment);
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Meetings need the Microsoft Edge WebView2 Runtime, which comes with Windows 11. Install it from " +
                "https://go.microsoft.com/fwlink/p/?LinkId=2124703 and try again.\n\n" + ex.Message, "SnapLain", MessageBoxButton.OK, MessageBoxImage.Warning);
            _ending = true;
            Close();
            return;
        }
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        string folder = System.IO.Path.Combine(AppContext.BaseDirectory, "Meetings", "Web");
        core.SetVirtualHostNameToFolderMapping(PageHost, folder, CoreWebView2HostResourceAccessKind.DenyCors);

        // The camera and microphone for the call only (SnapLain's page and Daily's), without asking each time.
        core.PermissionRequested += (_, e) =>
        {
            bool ours = Uri.TryCreate(e.Uri, UriKind.Absolute, out var from) && (from.Host == PageHost || DailyClient.IsDailyLink(from));
            if (!ours)
                e.State = CoreWebView2PermissionState.Deny;
            else if (e.PermissionKind is CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Microphone
                     or CoreWebView2PermissionKind.Notifications or CoreWebView2PermissionKind.ClipboardRead or CoreWebView2PermissionKind.Autoplay)
                e.State = CoreWebView2PermissionState.Allow;
        };
        // Links in the call (e.g. in chat) open in the user's browser, not over the meeting.
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var target) && target.Scheme is "https" or "http")
                OpenExternal(target.ToString());
        };
        core.NavigationStarting += (_, e) =>
        {
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var target) && target.Host != PageHost)
            {
                e.Cancel = true;
                if (target.Scheme is "https" or "http")
                    OpenExternal(target.ToString());
            }
        };
        core.WebMessageReceived += (_, e) => OnPageMessage(e.WebMessageAsJson);
        core.Navigate($"https://{PageHost}/call.html?room={Uri.EscapeDataString(_link.ToString())}");
        FitHeader();
    }

    void Post(object message)
    {
        if (_web.CoreWebView2 is { } core)
            core.PostWebMessageAsJson(JsonSerializer.Serialize(message));
    }

    void Toast(string text, bool warn = false) => Post(new { cmd = "toast", text, warn });

    void OnPageMessage(string json)
    {
        JsonElement m;
        try
        {
            m = JsonDocument.Parse(json).RootElement;
        }
        catch (JsonException)
        {
            return;
        }
        if (m.ValueKind != JsonValueKind.Object)
            return;
        string type = m.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "";
        switch (type)
        {
            case "state":
                OnCallState(Text(m, "state"), Text(m, "message"));
                break;
            case "people":
                int count = m.TryGetProperty("count", out var c) && c.TryGetInt32(out int n) ? n : 0;
                _peopleText.Text = count == 1 ? "Just you" : $"{count} people";
                _peopleChip.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
                break;
            case "unread":
                ShowUnread(m.TryGetProperty("count", out var u) && u.TryGetInt32(out int unread) ? unread : 0);
                break;
            case "sidebar":
                ShowSidebar(Text(m, "view"));
                break;
        }

        static string? Text(JsonElement m, string name) =>
            m.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    void OnCallState(string? state, string? message)
    {
        switch (state)
        {
            case "connecting":
                if (_joinedAt is null)
                {
                    SetStatus(Idle, "Connecting…");
                    _statusText.ToolTip = null;
                }
                break;
            case "lobby":
                if (_joinedAt is null)
                    SetStatus(Waiting, "Check your camera and microphone, then join");
                break;
            case "joined":
                _joinedAt ??= DateTime.Now;
                SetCallControls(true);
                Tick();
                break;
            case "error":
                SetStatus(Problem, _joinedAt is null ? "Couldn't join" : "Connection problem");
                if (_joinedAt is null)
                    SetCallControls(false);
                _statusText.ToolTip = string.IsNullOrWhiteSpace(message) ? null : message;
                break;
            case "left":
                _left?.TrySetResult();
                if (!_ending && _joinedAt is not null)
                    _ = LeftByCallAsync();
                break;
        }
    }

    /// <summary>The call ended from Daily's side (the meeting was ended or ran out of time): save and close.</summary>
    async Task LeftByCallAsync()
    {
        _ending = true;
        SetStatus(Idle, "The meeting has ended");
        SetCallControls(false);
        await FinishRecordingAsync();
        _notify("Meeting ended", "The meeting has ended.");
        Close();
    }

    // ---- recording ----

    void ToggleRecording()
    {
        if (_recorder is not null)
        {
            _recorder.Stop();
            return;
        }
        _ = RecordAsync();
    }

    /// <summary>The call area in screen pixels, where the recording is taken from.</summary>
    Int32Rect CallArea()
    {
        var topLeft = _web.PointToScreen(new Point(0, 0));
        var bottomRight = _web.PointToScreen(new Point(_web.ActualWidth, _web.ActualHeight));
        return new Int32Rect((int)topLeft.X, (int)topLeft.Y, (int)(bottomRight.X - topLeft.X) & ~1, (int)(bottomRight.Y - topLeft.Y) & ~1);
    }

    async Task RecordAsync()
    {
        var area = CallArea();
        if (area.Width < 16 || area.Height < 16)
            return;
        string path = CaptureLibrary.NewPath(DateTime.Now, "_meeting.mp4");
        Directory.CreateDirectory(CaptureLibrary.Folder);
        // Your voice and everyone else's (as the PC plays it), whatever the screen-recording settings say.
        var recorder = new ScreenRecorder(area, path, microphone: true, systemSound: true, camera: null,
            new RecordingOptions(CursorHighlight: false, ClickRings: false, ReduceNoise: AppSettings.Current.ReduceNoise));
        _recorder = recorder;
        ResizeMode = ResizeMode.NoResize; // the recording keeps to the area it started with
        ShowRecordingState();
        Tick();
        try
        {
            recorder.Start();
            var problems = await recorder.Started;
            Post(new { cmd = "announce", text = "This meeting is now being recorded.", toast = "Recording. Everyone has been told in the chat." });
            if (problems.Count > 0)
                _notify("Recording the meeting without some sound", string.Join("\n", problems));
            var length = await recorder.Completion;
            CaptureLibrary.NotifyChanged();
            if (!_ending)
                Post(new { cmd = "announce", text = "Recording stopped.", toast = $"Recording saved ({Clock(length)}). Find it in Recent captures." });
            _notify("Meeting recording saved", $"{System.IO.Path.GetFileName(path)}  ·  {Clock(length)}. Open it from Recent captures to edit it.");
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or OutOfMemoryException)
        {
            MessageBox.Show(this, $"The meeting recording failed and couldn't be saved:\n{ex.Message}", "SnapLain", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _recorder = null;
            ResizeMode = ResizeMode.CanResize;
            ShowRecordingState();
            SetCallControls(_joinedAt is not null && !_ending);
        }
    }

    /// <summary>Stops a recording that's running and waits for its file to be finished.</summary>
    async Task FinishRecordingAsync()
    {
        if (_recorder is not { } recorder)
            return;
        recorder.Stop();
        try
        {
            await recorder.Completion.WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (Exception ex) when (ex is TimeoutException or COMException or IOException or UnauthorizedAccessException or OutOfMemoryException)
        {
            // Reported by RecordAsync.
        }
    }

    // ---- leaving and ending ----

    async Task EndAsync()
    {
        if (_ending)
            return;
        bool endForEveryone = false;
        if (_hosted is not null)
        {
            var choice = EndMeetingDialog.Ask(this, recording: _recorder is not null);
            if (choice == EndMeetingDialog.Choice.Cancel)
                return;
            endForEveryone = choice == EndMeetingDialog.Choice.EndForEveryone;
        }
        _ending = true;
        _invitePopup.IsOpen = false;
        _end.IsEnabled = false;
        SetCallControls(false);
        SetStatus(Idle, endForEveryone ? "Ending the meeting…" : "Leaving…");
        await FinishRecordingAsync();
        // Leave the call properly, so the others see you go straight away.
        if (_joinedAt is not null && _web.CoreWebView2 is not null)
        {
            _left = new TaskCompletionSource();
            Post(new { cmd = "leave" });
            await Task.WhenAny(_left.Task, Task.Delay(3000));
        }
        if (endForEveryone && _hosted is not null && MeetingKey.Get() is { } key)
            await DailyClient.DeleteRoomAsync(key, _hosted.Name);
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_ending)
        {
            // The window's X does the same as Leave / End, with the same question for the host.
            e.Cancel = true;
            _ = EndAsync();
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _clock.Stop();
        _invitePopup.IsOpen = false;
        _web.Dispose();
        base.OnClosed(e);
    }
}

/// <summary>The host's choice when leaving their own meeting: leave it running, or end it for everyone.</summary>
sealed class EndMeetingDialog : Window
{
    public enum Choice { Cancel, Leave, EndForEveryone }

    Choice _choice = Choice.Cancel;

    EndMeetingDialog(Window owner, bool recording)
    {
        Title = "End meeting";
        Icon = owner.Icon;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = (Brush)Application.Current.FindResource("SurfaceBrush");
        Foreground = (Brush)Application.Current.FindResource("TextBrush");
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");

        Button Make(string text, string style, Choice choice)
        {
            var button = new Button
            {
                Style = (Style)Application.Current.FindResource(style), Content = text, Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(8, 0, 0, 0),
                FontWeight = FontWeights.SemiBold,
            };
            button.Click += (_, _) =>
            {
                _choice = choice;
                DialogResult = choice != Choice.Cancel;
            };
            return button;
        }
        var cancel = Make("Cancel", "GhostButton", Choice.Cancel);
        cancel.IsCancel = true;
        var leave = Make("Leave", "GhostButton", Choice.Leave);
        leave.BorderThickness = new Thickness(1);
        leave.BorderBrush = (Brush)Application.Current.FindResource("BorderBrush");
        leave.ToolTip = "Leave the call; the others can carry on with the link until it runs out";
        var end = Make("End for everyone", "RecordActionButton", Choice.EndForEveryone);
        end.ToolTip = "Close the meeting for everyone; the link stops working";

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(leave);
        buttons.Children.Add(end);

        var panel = new StackPanel { Margin = new Thickness(22, 20, 22, 20) };
        panel.Children.Add(new TextBlock { Text = "End the meeting for everyone?", FontSize = 15.5, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = "Ending removes everyone from the call and the invite link stops working. To step out and let the others carry on, choose Leave."
                + (recording ? "\n\nYour recording will be stopped and saved." : ""),
            Foreground = (Brush)Application.Current.FindResource("MutedBrush"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0),
        });
        panel.Children.Add(buttons);
        Content = panel;
    }

    public static Choice Ask(Window owner, bool recording)
    {
        var dialog = new EndMeetingDialog(owner, recording) { Owner = owner };
        dialog.ShowDialog();
        return dialog._choice;
    }
}
