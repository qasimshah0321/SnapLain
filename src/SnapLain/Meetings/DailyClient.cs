using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SnapLain.Meetings;

/// <summary>Who gets into a meeting with the link.</summary>
public enum RoomAccess
{
    /// <summary>Anyone with the link joins straight away.</summary>
    Open,
    /// <summary>People with the link ask to join, and the host lets them in (a waiting room).</summary>
    AskToJoin,
    /// <summary>Nobody new gets in, not even by asking; the people in the meeting stay.</summary>
    Locked,
}

/// <summary>
/// A meeting room: its name, the link people open to join, and how people get in. <see cref="OwnerToken"/> lets the
/// host in as the meeting's owner (to let people in, mute, remove); it's kept in memory only, never saved or logged.
/// </summary>
/// <param name="Personal">The user's own reusable room: it never expires and isn't deleted when the meeting ends.</param>
public sealed record MeetingRoom(string Name, Uri Url, DateTimeOffset Expires, RoomAccess Access = RoomAccess.Open, string? OwnerToken = null,
    bool Personal = false)
{
    public override string ToString() => $"MeetingRoom {{ Name = {Name}, Url = {Url}, Expires = {Expires}, Access = {Access}, Personal = {Personal} }}";
}

/// <param name="refused">Daily answered and turned the request down (not a key, network or server problem).</param>
/// <param name="status">Daily's HTTP status, when it answered.</param>
public sealed class MeetingException(string message, Exception? inner = null, bool refused = false, int status = 0) : Exception(message, inner)
{
    public bool Refused { get; } = refused;
    public int Status { get; } = status;
}

/// <summary>
/// Talks to Daily (daily.co), the video service meetings run on, with the user's own API key: makes a room for
/// a new meeting and removes it when the meeting ends. The call itself (cameras, sound, screen sharing, chat)
/// runs in Daily's own call page, which guests open from the link in any browser.
/// </summary>
public static class DailyClient
{
    static readonly Uri Api = new("https://api.daily.co/v1/");

    /// <summary>How long a room lasts at most; everyone is asked to leave when it runs out.</summary>
    public static readonly TimeSpan RoomLife = TimeSpan.FromHours(4);

    /// <summary>Replaceable so tests can check the requests without the network.</summary>
    internal static HttpClient Http { get; set; } = new() { BaseAddress = Api, Timeout = TimeSpan.FromSeconds(20) };

    static HttpRequestMessage Request(HttpMethod method, string path, string apiKey, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return request;
    }

    /// <summary>
    /// Makes a room with screen sharing and chat, and a token that lets the host in as its owner. With
    /// <paramref name="askToJoin"/>, the room is private: people with the link ask to join and the host lets them in.
    /// </summary>
    public static async Task<MeetingRoom> CreateRoomAsync(string apiKey, bool askToJoin = false, CancellationToken cancel = default)
    {
        var expires = DateTimeOffset.UtcNow + RoomLife;
        var access = askToJoin ? RoomAccess.AskToJoin : RoomAccess.Open;
        var body = new
        {
            // A random name: the link is the only way in, so it shouldn't be guessable.
            name = "snaplain-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(),
            privacy = Privacy(access),
            properties = new
            {
                exp = expires.ToUnixTimeSeconds(),
                eject_at_room_exp = true,
                enable_chat = true,
                enable_screenshare = true,
                enable_prejoin_ui = true,
                enable_people_ui = true,
                enable_knocking = access == RoomAccess.AskToJoin,
            },
        };
        var room = await SendAsync<RoomReply>(Request(HttpMethod.Post, "rooms", apiKey, body), cancel);
        if (room?.Url is not { } url || !Uri.TryCreate(url, UriKind.Absolute, out var link) || !IsDailyLink(link))
            throw new MeetingException("Daily didn't return a meeting link.");
        string name = room.Name ?? "";
        string token;
        try
        {
            token = await CreateOwnerTokenAsync(apiKey, name, expires, cancel);
        }
        catch
        {
            await DeleteRoomAsync(apiKey, name); // never leave a meeting behind that its host can't run
            throw;
        }
        return new MeetingRoom(name, link, expires, access, token);
    }

    /// <summary>How long the host's pass for a personal meeting lasts (the room itself never ends).</summary>
    public static readonly TimeSpan PersonalPassLife = TimeSpan.FromHours(12);

    /// <summary>
    /// The user's personal meeting: the room named <paramref name="name"/> if it still exists at Daily, or a new one
    /// that never expires. Who can get in follows <paramref name="askToJoin"/> each time. Returns the room with a host pass.
    /// </summary>
    public static async Task<MeetingRoom> OpenPersonalRoomAsync(string apiKey, string? name, bool askToJoin, CancellationToken cancel = default)
    {
        var access = askToJoin ? RoomAccess.AskToJoin : RoomAccess.Open;
        RoomReply? room = null;
        if (!string.IsNullOrEmpty(name))
        {
            try
            {
                room = await SendAsync<RoomReply>(Request(HttpMethod.Get, "rooms/" + Uri.EscapeDataString(name), apiKey), cancel);
            }
            catch (MeetingException ex) when (ex.Status == 404)
            {
                room = null; // removed at Daily (or by "New link"): make another
            }
        }
        if (room is not null)
        {
            await SetAccessAsync(apiKey, room.Name!, access, cancel);
        }
        else
        {
            var body = new
            {
                name = "snaplain-me-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(),
                privacy = Privacy(access),
                properties = new
                {
                    enable_chat = true,
                    enable_screenshare = true,
                    enable_prejoin_ui = true,
                    enable_people_ui = true,
                    enable_knocking = access == RoomAccess.AskToJoin,
                },
            };
            room = await SendAsync<RoomReply>(Request(HttpMethod.Post, "rooms", apiKey, body), cancel);
        }
        if (room?.Url is not { } url || !Uri.TryCreate(url, UriKind.Absolute, out var link) || !IsDailyLink(link) || room.Name is not { Length: > 0 } roomName)
            throw new MeetingException("Daily didn't return a meeting link.");
        string token = await CreateOwnerTokenAsync(apiKey, roomName, DateTimeOffset.UtcNow + PersonalPassLife, cancel);
        return new MeetingRoom(roomName, link, DateTimeOffset.MaxValue, access, token, Personal: true);
    }

    /// <summary>A meeting token for the host: joins as the room's owner, valid until the room ends.</summary>
    static async Task<string> CreateOwnerTokenAsync(string apiKey, string room, DateTimeOffset expires, CancellationToken cancel)
    {
        var body = new { properties = new { room_name = room, is_owner = true, exp = expires.ToUnixTimeSeconds() } };
        var reply = await SendAsync<TokenReply>(Request(HttpMethod.Post, "meeting-tokens", apiKey, body), cancel);
        return reply?.Token is { Length: > 0 } token ? token : throw new MeetingException("Daily didn't return a host pass for the meeting.");
    }

    /// <summary>Changes who can get in from now on; the people already in the meeting stay.</summary>
    public static Task SetAccessAsync(string apiKey, string room, RoomAccess access, CancellationToken cancel = default)
    {
        var body = new { privacy = Privacy(access), properties = new { enable_knocking = access == RoomAccess.AskToJoin } };
        return SendAsync<JsonElement>(Request(HttpMethod.Post, "rooms/" + Uri.EscapeDataString(room), apiKey, body), cancel);
    }

    static string Privacy(RoomAccess access) => access == RoomAccess.Open ? "public" : "private";

    /// <summary>Removes the room, so the link stops working. Quietly does nothing if it's already gone.</summary>
    public static async Task DeleteRoomAsync(string apiKey, string name, CancellationToken cancel = default)
    {
        try
        {
            await SendAsync<JsonElement>(Request(HttpMethod.Delete, "rooms/" + Uri.EscapeDataString(name), apiKey), cancel);
        }
        catch (MeetingException)
        {
            // Not found, or offline: the room runs out by itself anyway.
        }
    }

    /// <summary>Checks a key by listing one room; throws <see cref="MeetingException"/> with the reason if it doesn't work.</summary>
    public static Task CheckKeyAsync(string apiKey, CancellationToken cancel = default) =>
        SendAsync<JsonElement>(Request(HttpMethod.Get, "rooms?limit=1", apiKey), cancel);

    /// <summary>Only Daily's own call pages open in the meeting window (and get the camera and microphone).</summary>
    public static bool IsDailyLink(Uri link) =>
        link.Scheme == Uri.UriSchemeHttps && (link.Host == "daily.co" || link.Host.EndsWith(".daily.co", StringComparison.OrdinalIgnoreCase));

    static async Task<T?> SendAsync<T>(HttpRequestMessage request, CancellationToken cancel)
    {
        HttpResponseMessage response;
        try
        {
            response = await Http.SendAsync(request, cancel);
        }
        catch (HttpRequestException ex)
        {
            throw new MeetingException("Couldn't reach Daily. Check the internet connection.", ex);
        }
        catch (TaskCanceledException ex) when (!cancel.IsCancellationRequested)
        {
            throw new MeetingException("Daily didn't answer in time. Try again.", ex);
        }
        using (response)
        {
            string text = await response.Content.ReadAsStringAsync(cancel);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new MeetingException("Daily didn't accept the API key. Copy it again from dashboard.daily.co › Developers.",
                    status: (int)response.StatusCode);
            if (!response.IsSuccessStatusCode)
                throw new MeetingException($"Daily said: {ErrorText(text) ?? response.ReasonPhrase} ({(int)response.StatusCode}).",
                    refused: (int)response.StatusCode is >= 400 and < 500, status: (int)response.StatusCode);
            if (string.IsNullOrWhiteSpace(text))
                return default;
            try
            {
                return JsonSerializer.Deserialize<T>(text);
            }
            catch (JsonException ex)
            {
                throw new MeetingException("Daily's answer couldn't be read.", ex);
            }
        }
    }

    static string? ErrorText(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("info", out var info) ? info.GetString()
                : doc.RootElement.TryGetProperty("error", out var error) ? error.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    sealed class RoomReply
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("url")] public string? Url { get; set; }
    }

    sealed class TokenReply
    {
        [JsonPropertyName("token")] public string? Token { get; set; }
    }
}

/// <summary>The Daily API key, kept in the settings encrypted for this Windows user (DPAPI).</summary>
public static class MeetingKey
{
    static readonly byte[] Purpose = Encoding.UTF8.GetBytes("SnapLain meeting API key");

    public static string? Get()
    {
        if (Settings.AppSettings.Current.MeetingKeyProtected is not { Length: > 0 } stored)
            return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), Purpose, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null; // made by another Windows user, or damaged: ask for it again
        }
    }

    /// <summary>Stores the key (or forgets it when empty) and saves the settings; false if they couldn't be saved.</summary>
    public static bool Set(string? key)
    {
        Settings.AppSettings.Current.MeetingKeyProtected = string.IsNullOrWhiteSpace(key) ? null
            : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), Purpose, DataProtectionScope.CurrentUser));
        return Settings.AppSettings.Current.Save();
    }
}
