using System.Text;
using System.Text.RegularExpressions;
using Discord.WebSocket;
using DiscordBot.Settings;

namespace DiscordBot.Services.Profiles;

public class KarmaService
{
    private readonly DiscordSocketClient _client;
    private readonly KarmaGiving _giving;
    private readonly BotSettings _settings;

    private readonly HashSet<ulong> _canEditThanks;
    private readonly string _thanksRegex;

    public KarmaService(DiscordSocketClient client, DatabaseService databaseService, ILoggingService loggingService,
        BotSettings settings, UserSettings userSettings, GatewayAccess gatewayAccess, LogChannels logChannels)
    {
        _client = client;
        _settings = settings;
        _canEditThanks = new HashSet<ulong>(32);
        _giving = new KarmaGiving(userSettings.ThanksCooldown, userSettings.ThanksMinJoinTime,
            () => databaseService.Query, logChannels.IsComplaintChannel, loggingService);

        var sbThanks = new StringBuilder();
        var thx = userSettings.Thanks;
        sbThanks.Append(@"(?i)(?<!\bno\s*)\b(");
        foreach (var t in thx)
            sbThanks.Append(t).Append('|');
        sbThanks.Length--;
        sbThanks.Append(@")\b");

        _thanksRegex = sbThanks.ToString();

        if (!gatewayAccess.MessageContent)
            return;
        client.MessageReceived += EventGuard.Guarded<SocketMessage>(Thanks, nameof(Thanks));
        client.MessageUpdated += EventGuard.Guarded<Cacheable<IMessage, ulong>, SocketMessage, ISocketMessageChannel>(ThanksEdited, nameof(ThanksEdited));
    }

    #region Thank menu

    // Discord sends the message and its author with the command, so this needs neither privileged intent.

    /// <summary>Null when <paramref name="giver"/> may thank <paramref name="receiver"/> now, which starts their cooldown; else why not.</summary>
    public string? RefuseThank(IGuildUser giver, IUser receiver) => _giving.Refusal(giver, receiver);

    /// <summary>The channel with this ID, or null when there is none or the bot can't read it.</summary>
    public async Task<IChannel?> FindChannelAsync(ulong channelId)
    {
        try
        {
            return await ((IDiscordClient)_client).GetChannelAsync(channelId);
        }
        catch (Discord.Net.HttpException)
        {
            return null;
        }
    }

    /// <summary>Whether karma given in this channel is only told to the giver.</summary>
    public bool IsPrivate(IChannel? channel) => _giving.IsPrivate(channel);

    /// <summary>Counts the karma after <see cref="RefuseThank"/> allowed it, and returns the line that announces it.</summary>
    public Task<string> ThankAsync(IUser giver, IUser receiver) => _giving.GiveAsync(giver, [receiver]);

    public Task LogThankAsync(string announcement, IChannel? channel) => _giving.LogAsync(announcement, channel);

    #endregion

    private async Task ThanksEdited(Cacheable<IMessage, ulong> cachedMessage, SocketMessage messageParam,
        ISocketMessageChannel socketMessageChannel)
    {
        if (_canEditThanks.Contains(messageParam.Id)) await Thanks(messageParam);
    }

    private async Task Thanks(SocketMessage messageParam)
    {
        if (messageParam.Channel is not SocketGuildChannel channel || channel.Guild.Id != _settings.GuildId) return;

        if (messageParam.Author.IsBot)
            return;
        var match = Regex.Match(messageParam.Content, _thanksRegex);
        if (!match.Success)
            return;

        var userId = messageParam.Author.Id;
        var mentions = messageParam.MentionedUsers;
        mentions = mentions.Distinct().Where(who => !who.IsBot && who.Id != userId).ToList();

        const int defaultDelTime = 120;
        if (mentions.Count > 0)
        {
            var check = _giving.TryStart((IGuildUser)messageParam.Author, out var wait);
            if (check == ThankCheck.Cooldown)
            {
                await messageParam.Channel!.SendMessageAsync(
                        $"{messageParam.Author!.Mention} you must wait " +
                        $"{wait:ss} " +
                        "seconds before giving another karma point." + Environment.NewLine +
                        "(In the future, if you are trying to thank multiple people, include all their names in the thanks message.)")
                    .DeleteAfterTime(defaultDelTime)!;
                return;
            }

            if (check == ThankCheck.TooNew)
                return;

            var announcement = await _giving.GiveAsync(messageParam.Author, mentions.ToArray());

            _canEditThanks.Remove(messageParam.Id);

            await messageParam.Channel.SendMessageAsync(announcement);
            await _giving.LogAsync(announcement, channel);
        }

        if (mentions.Count == 0 && _canEditThanks.Add(messageParam.Id))
        {
            var _ = _canEditThanks.RemoveAfterSeconds(messageParam.Id, 240);
        }
    }
}
