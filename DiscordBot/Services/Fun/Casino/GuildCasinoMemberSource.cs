using Discord.WebSocket;
using DiscordBot.Settings;

namespace DiscordBot.Services.Fun.Casino;

/// <summary>The configured guild's members, as the gateway cache holds them (<c>AlwaysDownloadUsers</c> keeps it complete).</summary>
public class GuildCasinoMemberSource : ICasinoMemberSource
{
    private readonly DiscordSocketClient _client;
    private readonly ulong _guildId;

    public GuildCasinoMemberSource(DiscordSocketClient client, BotSettings settings)
    {
        _client = client;
        _guildId = settings.GuildId;

        client.UserJoined += EventGuard.Guarded<SocketGuildUser>(UserJoined, nameof(UserJoined));
        client.UserLeft += EventGuard.Guarded<SocketGuild, SocketUser>(UserLeft, nameof(UserLeft));
        client.GuildMemberUpdated += EventGuard.Guarded<Cacheable<SocketGuildUser, ulong>, SocketGuildUser>(GuildMemberUpdated, nameof(GuildMemberUpdated));
    }

    public event Func<string, string?, Task>? MemberChanged;

    public bool HasFullMemberList => _client.GetGuild(_guildId) is { IsConnected: true, HasAllMembers: true };

    public string? GetDisplayName(string userId) =>
        ulong.TryParse(userId, out var id) ? _client.GetGuild(_guildId)?.GetUser(id)?.DisplayName : null;

    private Task UserJoined(SocketGuildUser user) =>
        user.Guild.Id == _guildId ? Raise(user.Id, user.DisplayName) : Task.CompletedTask;

    private Task UserLeft(SocketGuild guild, SocketUser user) =>
        guild.Id == _guildId ? Raise(user.Id, null) : Task.CompletedTask;

    private Task GuildMemberUpdated(Cacheable<SocketGuildUser, ulong> before, SocketGuildUser after) =>
        after.Guild.Id == _guildId ? Raise(after.Id, after.DisplayName) : Task.CompletedTask;

    private Task Raise(ulong userId, string? displayName) =>
        MemberChanged?.Invoke(userId.ToString(), displayName) ?? Task.CompletedTask;
}
