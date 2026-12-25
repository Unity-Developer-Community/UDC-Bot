using DiscordBot.Extensions;

namespace DiscordBot.Services.Profiles;

public enum ThankCheck
{
    Allowed,
    /// <summary>The giver gave karma too recently.</summary>
    Cooldown,
    /// <summary>The giver joined too recently.</summary>
    TooNew,
}

/// <summary>
/// The rules, the counting and the log line that a "thanks" message and the Thank menu share, so that using both gives
/// no more karma than using one.
/// </summary>
internal sealed class KarmaGiving(int cooldownSeconds, int minJoinSeconds, Func<IServerUserRepo?> query,
    Func<IChannel?, bool> isComplaint, ILoggingService loggingService)
{
    // The menu runs beside the message handler, so checking the cooldown and starting it is one step.
    private readonly Dictionary<ulong, DateTime> _cooldown = new();

    /// <summary>
    /// Whether <paramref name="giver"/> may give karma now. When allowed, their cooldown starts here, before anything
    /// is counted. <paramref name="wait"/> is what is left of the cooldown when that is the refusal.
    /// </summary>
    public ThankCheck TryStart(IGuildUser giver, out TimeSpan wait)
    {
        wait = TimeSpan.Zero;
        lock (_cooldown)
        {
            if (_cooldown.HasUser(giver.Id))
            {
                wait = _cooldown[giver.Id] - DateTime.Now;
                return ThankCheck.Cooldown;
            }

            if (giver.JoinedAt + TimeSpan.FromSeconds(minJoinSeconds) > DateTime.Now)
                return ThankCheck.TooNew;

            _cooldown.AddCooldown(giver.Id, cooldownSeconds);
            return ThankCheck.Allowed;
        }
    }

    /// <summary>
    /// <see cref="TryStart"/> for the Thank menu, which also refuses the member themself and bots (a "thanks" message
    /// leaves those out of its mentions). Null when the karma can be given, else what to tell the member.
    /// </summary>
    public string? Refusal(IGuildUser giver, IUser receiver)
    {
        if (receiver.Id == giver.Id)
            return "You can't give karma to yourself.";
        if (receiver.IsBot || receiver.IsWebhook)
            return "Bots can't receive karma.";

        return TryStart(giver, out var wait) switch
        {
            ThankCheck.Cooldown => $"You must wait {Math.Ceiling(wait.TotalSeconds)} seconds before giving another karma point.",
            ThankCheck.TooNew => "You joined the server too recently to give karma.",
            _ => null,
        };
    }

    /// <summary>
    /// Counts the karma after <see cref="TryStart"/> allowed it, and returns the line that announces it. Only the IDs
    /// and names of the users are used, so they don't have to be cached members.
    /// </summary>
    public async Task<string> GiveAsync(IUser giver, IUser[] receivers)
    {
        var announcement = giver.GetUserPreferredName().ToBold() + " gave karma to " +
                           receivers.ToUserPreferredNameArray().ToBoldArray().ToCommaList() + ".";

        var dbQuery = query();
        if (dbQuery == null)
            return announcement;

        try
        {
            foreach (var receiver in receivers)
                await dbQuery.IncrementKarma(receiver.Id.ToString());

            await dbQuery.IncrementKarmaGiven(giver.Id.ToString());
        }
        catch
        {
            // Nothing was announced, so the member can try again at once.
            lock (_cooldown)
                _cooldown.Remove(giver.Id);
            throw;
        }

        return announcement;
    }

    /// <summary>Whether karma given in this channel stays out of sight: a complaint ticket, or a channel that can't be told apart from one.</summary>
    public bool IsPrivate(IChannel? channel) => channel == null || isComplaint(channel);

    /// <summary>Writes the log line, which names both members and the channel. Nothing from a complaint ticket is logged.</summary>
    public Task LogAsync(string announcement, IChannel? channel) =>
        IsPrivate(channel)
            ? Task.CompletedTask
            : loggingService.LogChannelAndFile($"{announcement} in channel {channel!.Name}");
}
