using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Discord.WebSocket;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DiscordBot.Services;

/// <summary>
/// Who is in the server, from the gateway's member list or from Discord's API one user at a time, which needs no intent.
/// It calls the API itself because Discord.Net answers null for every 404, also when the server or the route is unknown.
/// </summary>
public sealed class GuildMembershipSource(HttpClient http, string token, ulong guildId, Func<IReadOnlySet<ulong>?> memberList) : IMembershipSource
{
    private const int MaxAttempts = 3;
    private static readonly TimeSpan MaxRateLimitWait = TimeSpan.FromMinutes(1);

    public IReadOnlySet<ulong>? CompleteMemberList() => memberList();

    /// <summary>The gateway's member list, null while it is unavailable, incomplete or not sent to this bot.</summary>
    public static IReadOnlySet<ulong>? GatewayMemberList(DiscordSocketClient client, GatewayAccess access, ulong guildId)
    {
        if (!access.GuildMembers || client.ConnectionState != ConnectionState.Connected || client.CurrentUser is not { } bot
            || client.GetGuild(guildId) is not { IsConnected: true } guild)
            return null;
        return IfComplete(guild.Users.Select(u => u.Id).ToHashSet(), guild.MemberCount, bot.Id);
    }

    /// <summary>A list without the bot itself is not a member list, whatever the counts say: both are 0 during an outage.</summary>
    internal static IReadOnlySet<ulong>? IfComplete(IReadOnlySet<ulong> ids, int memberCount, ulong botId) =>
        memberCount > 0 && ids.Count >= memberCount && ids.Contains(botId) ? ids : null;

    public async Task<Membership> LookUpAsync(ulong userId, CancellationToken cancel)
    {
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"{DiscordConfig.APIUrl}guilds/{guildId}/members/{userId}");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bot", token);
                request.Headers.TryAddWithoutValidation("User-Agent", DiscordConfig.UserAgent);
                using var response = await http.SendAsync(request, cancel);

                if (response.StatusCode == HttpStatusCode.OK)
                    return Membership.Member;
                if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < MaxAttempts)
                {
                    var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5);
                    if (wait > MaxRateLimitWait)
                        return NoAnswer($"rate limited for {wait.TotalSeconds:0} s");
                    await Task.Delay(wait, cancel);
                    continue;
                }
                if (response.StatusCode == HttpStatusCode.NotFound && SaysNoSuchMember(await response.Content.ReadAsStringAsync(cancel)))
                    return Membership.Gone;
                return NoAnswer($"HTTP {(int)response.StatusCode}");
            }
        }
        catch (Exception e) when (!cancel.IsCancellationRequested)
        {
            return NoAnswer(e.Message);
        }
    }

    private static Membership NoAnswer(string reason)
    {
        LoggingService.LogToConsole($"[{nameof(GuildMembershipSource)}] A member lookup got no clear answer: {reason}", ExtendedLogSeverity.Warning);
        return Membership.Unknown;
    }

    /// <summary>Unknown member, or unknown user: an account that doesn't exist can't be a member either.</summary>
    private static bool SaysNoSuchMember(string body)
    {
        try
        {
            return JToken.Parse(body) is JObject error && error["code"] is { Type: JTokenType.Integer } code
                   && (DiscordErrorCode)(int)code is DiscordErrorCode.UnknownMember or DiscordErrorCode.UnknownUser;
        }
        catch (JsonException) { return false; }
    }
}
