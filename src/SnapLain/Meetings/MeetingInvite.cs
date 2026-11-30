using System.Globalization;
using System.Text;

namespace SnapLain.Meetings;

/// <summary>
/// A meeting planned for later, as a calendar invitation: an .ics file (opens in Outlook, Windows Calendar, Google
/// Calendar and the rest, which then send it to people), and the same thing as plain text to paste in a message.
/// The link is the user's personal meeting link, which keeps working, so the meeting is there whenever it starts.
/// </summary>
public sealed record MeetingInvite(string Title, DateTimeOffset Start, TimeSpan Length, Uri Link)
{
    /// <summary>The lengths offered, in minutes.</summary>
    public static readonly int[] Lengths = { 15, 30, 45, 60, 90, 120 };

    public DateTimeOffset End => Start + Length;

    /// <summary>The invitation as an iCalendar (RFC 5545) event, with a reminder 10 minutes before.</summary>
    /// <param name="id">The event's unique ID; the same ID updates the event rather than adding another.</param>
    /// <param name="now">When it's made (for the DTSTAMP).</param>
    public string ToIcs(string id, DateTimeOffset now)
    {
        string link = Link.ToString();
        var ics = new StringBuilder();
        void Line(string text)
        {
            // Lines longer than 75 bytes are folded: a line break and a space (a continuation).
            var bytes = Encoding.UTF8.GetBytes(text);
            if (bytes.Length <= 75)
            {
                ics.Append(text).Append("\r\n");
                return;
            }
            int lineBytes = 0;
            foreach (var element in EnumerateRunes(text))
            {
                int size = Encoding.UTF8.GetByteCount(element);
                if (lineBytes + size > 75)
                {
                    ics.Append("\r\n ");
                    lineBytes = 1;
                }
                ics.Append(element);
                lineBytes += size;
            }
            ics.Append("\r\n");
        }
        Line("BEGIN:VCALENDAR");
        Line("VERSION:2.0");
        Line("PRODID:-//SnapLain//Meetings//EN");
        Line("CALSCALE:GREGORIAN");
        Line("METHOD:PUBLISH");
        Line("BEGIN:VEVENT");
        Line("UID:" + Escape(id));
        Line("DTSTAMP:" + Utc(now));
        Line("DTSTART:" + Utc(Start));
        Line("DTEND:" + Utc(End));
        Line("SUMMARY:" + Escape(Title));
        Line("LOCATION:" + Escape(link));
        Line("URL:" + link);
        Line("DESCRIPTION:" + Escape(Description));
        Line("BEGIN:VALARM");
        Line("ACTION:DISPLAY");
        Line("DESCRIPTION:" + Escape(Title));
        Line("TRIGGER:-PT10M");
        Line("END:VALARM");
        Line("END:VEVENT");
        Line("END:VCALENDAR");
        return ics.ToString();
    }

    string Description => $"Join the meeting: {Link}\n\nIt opens in the browser (Chrome, Edge, Firefox or Safari); nothing to install.";

    /// <summary>The invitation as text, in the user's own date and time format, to paste in an email or chat.</summary>
    public string ToText(CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var local = Start.ToLocalTime();
        string zone = TimeZoneInfo.Local.IsDaylightSavingTime(local.DateTime) ? TimeZoneInfo.Local.DaylightName : TimeZoneInfo.Local.StandardName;
        return $"{Title}\n" +
               $"{local.ToString("dddd d MMMM yyyy", culture)}, {local.ToString("t", culture)} – {End.ToLocalTime().ToString("t", culture)} ({zone})\n" +
               $"Join: {Link}";
    }

    /// <summary>A file name for the invitation: the title and date, with nothing Windows won't allow.</summary>
    public string FileName()
    {
        var name = new StringBuilder();
        foreach (char c in Title.Trim())
            name.Append(Array.IndexOf(System.IO.Path.GetInvalidFileNameChars(), c) >= 0 ? '-' : c);
        string title = name.Length == 0 ? "Meeting" : name.ToString();
        if (title.Length > 60)
            title = title[..60].TrimEnd();
        return $"{title} {Start.ToLocalTime():yyyy-MM-dd HHmm}.ics";
    }

    static string Utc(DateTimeOffset time) => time.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    /// <summary>Text escaped for an iCalendar value: backslash, semicolon, comma and line breaks.</summary>
    static string Escape(string text) => text
        .Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,")
        .Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\\n");

    static IEnumerable<string> EnumerateRunes(string text)
    {
        foreach (var rune in text.EnumerateRunes())
            yield return rune.ToString();
    }
}
