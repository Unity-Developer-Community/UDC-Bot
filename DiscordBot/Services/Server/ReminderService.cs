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
}

public class ReminderService
{
    private const string ServiceName = "ReminderService";

    // Bot responds to reminder request, any users who also use this emoji on the message will be pinged when the reminder is triggered.
    public static readonly Emoji BotResponseEmoji = new("✅");

    public bool IsRunning { get; private set; }

    private DateTime _nearestReminder = DateTime.Now;

    private readonly DiscordSocketClient _client;
    private readonly ILoggingService _loggingService;
    private List<ReminderItem> _reminders = new List<ReminderItem>();

    private readonly ChannelInfo _botCommandsChannel;
    private readonly string _serverRootPath;
    private bool _hasChangedSinceLastSave = false;
    private readonly CancellationToken _shutdownToken;

    private const int _maxUserReminders = 10;
    /// <summary>Discord's privileged-intent review requires stored message content to be kept 30 days or less.</summary>
    public static readonly TimeSpan MaxReminderDelay = TimeSpan.FromDays(30);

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
        if (IsRunning) return;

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
        global::DiscordBot.Utils.SerializeUtil.SerializeFile($"{_serverRootPath}/reminders.json", _reminders);
    }
    private void LoadReminders()
    {
        _reminders = global::DiscordBot.Utils.SerializeUtil.DeserializeFile<List<ReminderItem>>($"{_serverRootPath}/reminders.json");
    }
    public void AddReminder(ReminderItem reminder)
    {
        _reminders.Add(reminder);
        _hasChangedSinceLastSave = true;

        // We check if this reminder is sooner than the next one
        if (_nearestReminder > reminder.When)
            _nearestReminder = reminder.When;
    }

    public bool UserHasTooManyReminders(ulong userId)
    {
        return _reminders.FindAll(x => x.UserId == userId).Count >= _maxUserReminders;
    }

    public static bool IsTooFarAway(DateTime when, DateTime now) => when - now > MaxReminderDelay;

    public List<ReminderItem> GetUserReminders(ulong userId)
    {
        return _reminders.FindAll(x => x.UserId == userId);
    }

    public int RemoveReminders(IUser user, int index = 0)
    {
        int count = 0;
        if (index == 0)
            count = _reminders.RemoveAll(x => x.UserId == user.Id);
        else
        {
            var userReminders = GetUserReminders(user.Id);
            if (userReminders.Count < index)
                return -1;

            _reminders.Remove(userReminders[index - 1]);
            count = 1;
        }

        if (count != 0)
            _hasChangedSinceLastSave = true;
        return count;
    }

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
                    SaveReminders();
                    _hasChangedSinceLastSave = false;
                }

                await Task.Delay(1000, _shutdownToken);

                var now = DateTime.Now;
                // We wait until we know at least one reminder needs to be checked
                if (now <= _nearestReminder || _reminders.Count <= 0) continue;

                List<ReminderItem> remindersToCheck = _reminders.Where(r => r.When <= now).ToList();
                _hasChangedSinceLastSave = true;

                foreach (ReminderItem reminder in remindersToCheck)
                {
                    _reminders.Remove(reminder);

                    IUserMessage? message = null;
                    var channel = _client.GetChannel(reminder.ChannelId) as SocketTextChannel;
                    if (channel != null)
                        message = await channel.GetMessageAsync(reminder.MessageId) as IUserMessage;

                    // We reply to their original message
                    if (message != null)
                    {
                        string botResponse = $"Reminding {message.Author.Mention}: \"{reminder.Message}\"";
                        // Get the people who reacted to the message 
                        var includeUsers = await message.GetReactionUsersAsync(BotResponseEmoji, 10).FlattenAsync();
                        string extraUsers = string.Empty;
                        foreach (IUser includeUser in includeUsers)
                        {
                            if (includeUser.IsBot)
                                continue;
                            if (includeUser.Id == message.Author.Id)
                                continue;

                            extraUsers += $"{includeUser.Mention} ";
                        }
                        extraUsers = extraUsers.TrimEnd();

                        // If there are any extra users, we add them to the bot response
                        if (extraUsers != string.Empty)
                            botResponse += $"\n({extraUsers} also signed on {BotResponseEmoji})";

                        await message.ReplyAsync(botResponse);
                        continue;
                    }
                    // If channel is null we get the bot command channel, and send the message there
                    channel ??= _client.GetChannel(_botCommandsChannel.Id) as SocketTextChannel;
                    var user = await _client.GetUserAsync(reminder.UserId);
                    if (user == null) continue;

                    if (channel != null)
                        await channel.SendMessageAsync(
                            $"{user.Mention} reminder: \"{reminder.Message}\"");
                }

                // Find the nearest reminder in _reminders and set if there is at least 1 reminder
                if (_reminders.Count > 0)
                    _nearestReminder = _reminders.Min(x => x.When);
            }
        }
        catch (OperationCanceledException)
        {
            // Save any pending changes on shutdown
            if (_hasChangedSinceLastSave)
                SaveReminders();
        }
        catch (Exception e)
        {
            // Catch and show exception
            await _loggingService.LogChannelAndFile($"Reminder Service has crashed.\nException Msg: {e.Message}.", ExtendedLogSeverity.Warning);
            IsRunning = false;
        }
    }

    public bool RestartService()
    {
        Initialize();
        return IsRunning;
    }
}
