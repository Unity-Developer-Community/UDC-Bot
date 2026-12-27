using System.Net;
using Discord.Net;
using Discord.Rest;
using Discord.WebSocket;
using DiscordBot.Services.Server;

namespace DiscordBot.Services.Logging;

/// <summary>
/// Reads and deletes over REST. The gateway's cached channel isn't used: its message cache can have gaps after a
/// reconnect, and a skipped message would never be looked at again.
/// </summary>
internal sealed class DiscordSweepChannel(DiscordSocketClient client, ulong channelId, string name) : ITemporaryChannel
{
    internal const int PageSize = 100;

    public string Name => name;

    // Long enough to wait for Discord's rate limit on old messages (30 per 2 minutes and channel; Discord.Net gives up at once
    // when the wait is longer than this), shorter than BotDeletionRegistry.Lifetime.
    private static RequestOptions Options(CancellationToken cancel) =>
        new() { Timeout = (int)TimeSpan.FromMinutes(4).TotalMilliseconds, CancelToken = cancel };

    private IRestMessageChannel? _channel;

    private async Task<IRestMessageChannel> ChannelAsync(CancellationToken cancel) =>
        _channel ??= await client.Rest.GetChannelAsync(channelId, Options(cancel)) as IRestMessageChannel
            ?? throw new InvalidOperationException($"channel {channelId} not found, or it has no messages");

    public async Task<IReadOnlyCollection<SweepMessage>> ReadBeforeAsync(ulong beforeId, CancellationToken cancel)
    {
        var channel = await ChannelAsync(cancel);
        var messages = await channel.GetMessagesAsync(beforeId, Direction.Before, PageSize, Options(cancel)).FlattenAsync();
        return messages.Select(m => new SweepMessage(m.Id, m.Author.Id, m.IsPinned)).ToList();
    }

    public async Task DeleteAsync(ulong messageId, CancellationToken cancel)
    {
        var channel = await ChannelAsync(cancel);
        try
        {
            await channel.DeleteMessageAsync(messageId, Options(cancel));
        }
        catch (HttpException e) when (e.HttpCode == HttpStatusCode.NotFound)
        {
            // Already deleted.
        }
    }

    public async Task BulkDeleteAsync(IReadOnlyCollection<ulong> messageIds, CancellationToken cancel)
    {
        if (await ChannelAsync(cancel) is not ITextChannel channel)
            throw new InvalidOperationException($"channel {channelId} doesn't support bulk deletes");
        await channel.DeleteMessagesAsync(messageIds, Options(cancel));
    }
}
