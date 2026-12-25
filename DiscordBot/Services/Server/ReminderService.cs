using System.Text.RegularExpressions;
using Discord.WebSocket;
using DiscordBot.Settings;

namespace DiscordBot.Services.Server;

[Serializable]
public class ReminderItem
{
    public ulong ChannelId { get; set; }
    public ulong MessageId { get; set; }
    public ulong UserId { get; set; }
    public string Message { get; set; } = null!;
    public DateTime When { get; set; }

    // Set when no place took it. Not public, so it is neither saved nor exported: a restart tries at once.
    internal DateTime RetryAt { get; set; }

    internal DateTime NextTry => RetryAt > When ? RetryAt : When;
}

/// <summary>Why a new reminder isn't accepted.</summary>
public enum ReminderRefusal
{
    None,
    /// <summary>The time couldn't be read, or isn't ahead of now.</summary>
    NotInTheFuture,
    TooFar,
    TooSoon,
    TooMany,
}

public class ReminderService : IMemberDataStore
{
    private const string ServiceName = "ReminderService";
    /// <summary>The name of the reminders in a member's export.</summary>
    public const string StoreName = "Reminders";

    // The bot reacts with this to a reminder's message (the member's "!remindme", or its own reply to /remind add).
    // Anyone else who reacts with it is pinged too when the reminder is due.
    public static readonly Emoji BotResponseEmoji = new("✅");

    public bool IsRunning { get; private set; }

    private DateTime _nearestReminder = DateTime.Now;

    private readonly DiscordSocketClient _client;
    private readonly ILoggingService _loggingService;
    // Commands, the check loop and data deletion change the list from different threads.
    private readonly object _remindersLock = new();
    private List<ReminderItem> _reminders = new List<ReminderItem>();

    private readonly ChannelInfo _botCommandsChannel;
    private readonly string _serverRootPath;
    private bool _hasChangedSinceLastSave = false;
    private readonly CancellationToken _shutdownToken;

    private const int _maxUserReminders = 10;
    private const int _maxMessageLength = 100;
    private const int _minDelaySeconds = 30;
    /// <summary>How far ahead a reminder can be set, and so how long its text is stored: a year, leap day included.</summary>
    public static readonly TimeSpan MaxReminderDelay = TimeSpan.FromDays(366);
    // For a due reminder that no place took: how long until the next try, and how late it is when the bot gives up.
    private static readonly TimeSpan _retryDelay = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan _giveUpAfter = TimeSpan.FromHours(24);

    public ReminderService(DiscordSocketClient client, ILoggingService loggingService, BotSettings settings,
        CancellationTokenSource cts)
    {
        _client = client;
        _loggingService = loggingService;
        _botCommandsChannel = settings.Channels.BotCommands;
        _serverRootPath = settings.ServerRootPath;
        _shutdownToken = cts.Token;

        Initialize();
    }

    private void Initialize()
    {
        LoadReminders();
        if (_reminders == null)
        {
            _loggingService.LogAction($"[{ServiceName}] Couldn't load reminders.json: starting with no reminders.", ExtendedLogSeverity.Warning);
            _reminders = new List<ReminderItem>();
        }
        else
        {
            _loggingService.LogAction($"[{ServiceName}] {PendingLine(_reminders)}", ExtendedLogSeverity.Info);
        }
        Start();
    }

    private void Start()
    {
        IsRunning = true;
        Task.Run(CheckReminders);
    }

    /// <summary><c>3 pending, next due &lt;t:…:R&gt;.</c></summary>
    internal static string PendingLine(IReadOnlyCollection<ReminderItem> reminders)
    {
        if (reminders.Count == 0)
            return "No pending reminders.";
        var next = new DateTimeOffset(reminders.Min(r => r.When));
        return $"{reminders.Count} pending, next due {AuditLogCards.Timestamp(next, 'R')}.";
    }

    // Serialize Reminders to file
    public void SaveReminders()
    {
        lock (_remindersLock)
            global::DiscordBot.Utils.SerializeUtil.SerializeFile($"{_serverRootPath}/reminders.json", _reminders);
    }
    private void LoadReminders()
    {
        _reminders = global::DiscordBot.Utils.SerializeUtil.DeserializeFile<List<ReminderItem>>($"{_serverRootPath}/reminders.json");
    }
    public void AddReminder(ReminderItem reminder)
    {
        lock (_remindersLock)
            _reminders.Add(reminder);
        _hasChangedSinceLastSave = true;

        // We check if this reminder is sooner than the next one
        if (_nearestReminder > reminder.When)
            _nearestReminder = reminder.When;
    }

    public static bool IsTooFarAway(DateTime when, DateTime now) => when - now > MaxReminderDelay;

    /// <summary>Whether <paramref name="userId"/> can set a reminder for <paramref name="when"/>.</summary>
    public ReminderRefusal Check(ulong userId, DateTime when) => Check(when, DateTime.Now, GetUserReminders(userId).Count);

    internal static ReminderRefusal Check(DateTime when, DateTime now, int pending)
    {
        if (when < now) return ReminderRefusal.NotInTheFuture;
        if (IsTooFarAway(when, now)) return ReminderRefusal.TooFar;
        // Plus the second that Set adds.
        if ((uint)(when.AddSeconds(1) - now).TotalSeconds < _minDelaySeconds) return ReminderRefusal.TooSoon;
        return pending >= _maxUserReminders ? ReminderRefusal.TooMany : ReminderRefusal.None;
    }

    /// <summary>The text as it is stored: cut to the limit, with a placeholder when there is none.</summary>
    public static string CleanMessage(string message)
    {
        if (message.Length > _maxMessageLength)
            message = message[.._maxMessageLength];
        return message == string.Empty ? "No message specified" : message;
    }

    /// <summary>True for text that names a role, <c>@everyone</c> or <c>@here</c>, which a reminder may not.</summary>
    public static bool MentionsGroup(string text) => Regex.IsMatch(text, @"@everyone|@here|<@&\d+>");

    /// <summary>Replaces user mentions with the bold name from <paramref name="name"/>, or removes them when it has none.</summary>
    public static string NameUserMentions(string text, Func<ulong, string?> name) => Regex.Replace(text, @"<@!?(\d+)>",
        match => ulong.TryParse(match.Groups[1].Value, out var id) && name(id) is { } found ? found.ToBold() : "");

    /// <summary>
    /// Stores a reminder that passed <see cref="Check(ulong, DateTime)"/>. <paramref name="messageId"/> is the message the
    /// reminder replies to when due, and whose reactions say who else to ping.
    /// </summary>
    public void Set(ulong userId, ulong channelId, ulong messageId, string message, DateTime when) =>
        AddReminder(new ReminderItem
        {
            UserId = userId,
            MessageId = messageId,
            ChannelId = channelId,
            Message = CleanMessage(message),
            // Plus 1 second so we don't count the second we're on now as a second past.
            When = when.AddSeconds(1),
        });

    /// <summary>A member's reminders, numbered as <c>removereminder</c> and <c>/remind remove</c> count them.</summary>
    public static Embed ListEmbed(string username, ulong guildId, IReadOnlyList<ReminderItem> reminders)
    {
        var embed = new EmbedBuilder()
            .WithTitle($"{username} Reminders")
            .WithColor(new Color(0x89CFF0));
        var index = 1;
        foreach (var reminder in reminders)
        {
            var msgLink = global::DiscordBot.Utils.Utils.MessageLinkBack(guildId, reminder.ChannelId, reminder.MessageId);
            var timeLeft = global::DiscordBot.Utils.Utils.FormatTime((uint)Math.Max(0, (reminder.When - DateTime.Now).TotalSeconds));
            embed.AddField(
                $"#{index++} | {timeLeft}",
                $"[Link]({msgLink}) \"{reminder.Message}\"");
        }
        return embed.Build();
    }

    /// <summary>
    /// The reply to a due reminder. The owner comes from the reminder, not from the message it replies to: that one is
    /// the bot's own for <c>/remind add</c>.
    /// </summary>
    internal static string DueText(ReminderItem reminder, IEnumerable<IUser> reactors)
    {
        var text = $"Reminding {MentionUtils.MentionUser(reminder.UserId)}: \"{reminder.Message}\"";
        var others = string.Join(" ", reactors.Where(u => !u.IsBot && u.Id != reminder.UserId).Select(u => u.Mention));
        return others.Length == 0 ? text : $"{text}\n({others} also signed on {BotResponseEmoji})";
    }

    public List<ReminderItem> GetUserReminders(ulong userId)
    {
        lock (_remindersLock)
            return _reminders.FindAll(x => x.UserId == userId);
    }

    public int RemoveReminders(IUser user, int index = 0)
    {
        int count = 0;
        lock (_remindersLock)
        {
            if (index == 0)
                count = _reminders.RemoveAll(x => x.UserId == user.Id);
            else
            {
                var userReminders = GetUserReminders(user.Id);
                if (index < 0 || userReminders.Count < index)
                    return -1;

                _reminders.Remove(userReminders[index - 1]);
                count = 1;
            }
        }

        if (count != 0)
            _hasChangedSinceLastSave = true;
        return count;
    }

    #region Member data

    string IMemberDataStore.ExportName => StoreName;

    IReadOnlyCollection<ulong> IMemberDataStore.MemberIds()
    {
        lock (_remindersLock)
            return _reminders.Select(r => r.UserId).ToHashSet();
    }

    object? IMemberDataStore.Export(ulong userId) => GetUserReminders(userId) is { Count: > 0 } reminders ? reminders : null;

    int IMemberDataStore.Erase(ulong userId)
    {
        int count;
        lock (_remindersLock)
            count = _reminders.RemoveAll(x => x.UserId == userId);
        if (count > 0)
        {
            // At once, because the check loop stops when it hits an error; the flag is for when this save fails.
            _hasChangedSinceLastSave = true;
            SaveReminders();
        }
        return count;
    }

    #endregion

    // Check if reminders are due in an async task that loops from the constructor
    private async Task CheckReminders()
    {
        try
        {
            while (!_shutdownToken.IsCancellationRequested)
            {
                // We check if there has been a change to the reminders list since the last update.
                if (_hasChangedSinceLastSave)
                {
                    _hasChangedSinceLastSave = false;
                    SaveReminders();
                }

                await Task.Delay(1000, _shutdownToken);

                // We wait until we know at least one reminder needs to be checked
                if (DateTime.Now <= _nearestReminder || _reminders.Count <= 0) continue;

                await SendDue(() => DateTime.Now, DeliverReminder);

                // Find the nearest reminder in _reminders and set if there is at least 1 reminder
                lock (_remindersLock)
                {
                    if (_reminders.Count > 0)
                        _nearestReminder = _reminders.Min(x => x.NextTry);
                }
            }
        }
        catch (OperationCanceledException) when (_shutdownToken.IsCancellationRequested)
        {
            // Save any pending changes on shutdown
            if (_hasChangedSinceLastSave)
                SaveReminders();
        }
        catch (Exception e)
        {
            // Before logging, so that !remindersreboot works whatever happens to the log.
            IsRunning = false;
            await _loggingService.LogChannelAndFile($"Reminder Service has crashed.\nException Msg: {e.Message}.", ExtendedLogSeverity.Warning);
        }
    }

    /// <summary>
    /// Sends what is due. A reminder leaves the list only once a place took it, or when it is too late to try again.
    /// </summary>
    internal async Task SendDue(Func<DateTime> clock, Func<ReminderItem, Task> deliver)
    {
        var now = clock();
        List<ReminderItem> due;
        lock (_remindersLock)
            due = _reminders.Where(r => r.NextTry <= now).ToList();

        await SendEach(due,
            async reminder =>
            {
                lock (_remindersLock)
                {
                    // Deleted by its owner while an earlier one was sent.
                    if (!_reminders.Contains(reminder))
                        return;
                }
                await deliver(reminder);
                Forget(reminder);
            },
            (reminder, e) => NotSent(reminder, clock(), e));
    }

    // It stayed in the list while it was sent, so one that its owner deleted meanwhile doesn't come back.
    private Task NotSent(ReminderItem reminder, DateTime now, Exception e)
    {
        string line;
        if (now - reminder.When > _giveUpAfter)
        {
            Forget(reminder);
            line = "Gave up on a reminder that is more than a day late";
        }
        else
        {
            reminder.RetryAt = now + _retryDelay;
            line = $"Couldn't send a reminder anywhere, trying again in {_retryDelay.TotalMinutes} minutes";
        }
        return _loggingService.LogChannelAndFile($"[{ServiceName}] {line}: {e.Message}", ExtendedLogSeverity.Warning);
    }

    private void Forget(ReminderItem reminder)
    {
        lock (_remindersLock)
        {
            if (!_reminders.Remove(reminder))
                return;
        }
        _hasChangedSinceLastSave = true;
    }

    /// <summary>Sends each reminder on its own: one that fails doesn't stop the ones after it.</summary>
    internal static async Task SendEach(IEnumerable<ReminderItem> reminders, Func<ReminderItem, Task> send,
        Func<ReminderItem, Exception, Task> failed)
    {
        foreach (var reminder in reminders)
        {
            try
            {
                await send(reminder);
            }
            catch (Exception e)
            {
                await failed(reminder, e);
            }
        }
    }

    private Task DeliverReminder(ReminderItem reminder) => Deliver(reminder,
        () => SendInChannel(reminder),
        text => SendDirectMessage(reminder.UserId, text),
        SendToBotCommands,
        line => _loggingService.LogChannelAndFile($"[{ServiceName}] {line}", ExtendedLogSeverity.LowWarning));

    /// <summary>
    /// Sends a due reminder to the first place that takes it: the channel it was set in, a DM, then a ping in the bot
    /// commands channel. The ping never holds the text, which others would read there.
    /// </summary>
    /// <param name="toChannel">False when the channel no longer exists.</param>
    internal static async Task Deliver(ReminderItem reminder, Func<Task<bool>> toChannel, Func<string, Task> toDm,
        Func<string, Task> toBotCommands, Func<string, Task> warn)
    {
        try
        {
            if (await toChannel())
                return;
        }
        catch (Exception e)
        {
            // /remind add works in channels the bot can't read or post in.
            await warn($"Couldn't send a reminder in <#{reminder.ChannelId}>, trying a DM: {e.Message}");
        }

        try
        {
            await toDm(PlainText(reminder));
            return;
        }
        catch (Exception e)
        {
            await warn($"Couldn't send a reminder by DM, pinging in the bot commands channel: {e.Message}");
        }

        await toBotCommands($"{MentionUtils.MentionUser(reminder.UserId)}, your reminder is due, but I couldn't post it where you set it or send it by DM.");
    }

    /// <summary>A due reminder that isn't a reply to its message.</summary>
    private static string PlainText(ReminderItem reminder) =>
        $"{MentionUtils.MentionUser(reminder.UserId)} reminder: \"{reminder.Message}\"";

    // A reminder can't ping a role or everyone, whatever its text says.
    private static AllowedMentions UsersOnly => new(AllowedMentionTypes.Users);

    private async Task<bool> SendInChannel(ReminderItem reminder)
    {
        // Asks Discord when the channel isn't cached, as an archived thread isn't.
        if (await _client.GetChannelAsync(reminder.ChannelId) is not IMessageChannel channel)
            return false;

        if (!await ReplyToReminder(channel, reminder))
            await channel.SendMessageAsync(PlainText(reminder), allowedMentions: UsersOnly);
        return true;
    }

    /// <summary>Replies to the reminder's message; false when that message is gone.</summary>
    private static async Task<bool> ReplyToReminder(IMessageChannel channel, ReminderItem reminder)
    {
        if (await channel.GetMessageAsync(reminder.MessageId) is not IUserMessage message)
            return false;

        // Get the people who reacted to the message
        var reactors = await message.GetReactionUsersAsync(BotResponseEmoji, 10).FlattenAsync();
        await message.ReplyAsync(DueText(reminder, reactors), allowedMentions: UsersOnly);
        return true;
    }

    private async Task SendDirectMessage(ulong userId, string text)
    {
        var user = await _client.GetUserAsync(userId) ?? throw new InvalidOperationException("User not found");
        await user.SendMessageAsync(text, allowedMentions: UsersOnly);
    }

    private async Task SendToBotCommands(string text)
    {
        if (await _client.GetChannelAsync(_botCommandsChannel.Id) is not IMessageChannel channel)
            throw new InvalidOperationException("The bot commands channel wasn't found");
        await channel.SendMessageAsync(text, allowedMentions: UsersOnly);
    }

    /// <summary>
    /// Starts the loop again after a crash, with the reminders in memory. The file isn't read: when saving it is what
    /// failed, it lacks newer reminders and still has ones that were sent. It is written again instead.
    /// </summary>
    public bool RestartService()
    {
        if (!IsRunning)
        {
            _hasChangedSinceLastSave = true;
            Start();
        }
        return IsRunning;
    }
}
