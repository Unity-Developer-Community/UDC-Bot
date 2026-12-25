using Discord.Interactions;
using DiscordBot.Services;

namespace DiscordBot.Modules.Server;

[Group("remind", "Reminders, up to 30 days away")]
public class ReminderSlashModule : InteractionModuleBase<SocketInteractionContext>
{
    public ReminderService ReminderService { get; set; } = null!;

    [SlashCommand("add", "Set a reminder. Others can react to the reply to be pinged too")]
    public async Task Add(
        [Summary("time", "How long from now, for example 1h30m or 2 days")] string time,
        [Summary("message", "What to remind you of (the first 100 characters are kept)")] string message = "")
    {
        message = message.Trim();
        if (ReminderService.MentionsGroup(message))
        {
            await RespondAsync("You can't mention groups or roles in a reminder.", ephemeral: true);
            return;
        }

        var when = ParseTime(time);
        var refusal = ReminderService.Check(Context.User.Id, when);
        if (refusal != ReminderRefusal.None)
        {
            await RespondAsync(RefusalText(refusal), ephemeral: true);
            return;
        }

        message = ReminderService.CleanMessage(ReminderService.NameUserMentions(message,
            id => Context.Guild.GetUser(id)?.GetUserPreferredName()));
        var delay = global::DiscordBot.Utils.Utils.FormatTime((uint)Math.Max(0, (when - DateTime.Now).TotalSeconds + 1));

        // The reply is the reminder's message, as the member's own message is for !remindme: it must stay and be public.
        await RespondAsync($"Reminder set for {delay}: \"{message}\"\n-# React with {ReminderService.BotResponseEmoji} to be pinged too.",
            allowedMentions: AllowedMentions.None);
        var reply = await GetOriginalResponseAsync();
        ReminderService.Set(Context.User.Id, Context.Interaction.ChannelId!.Value, reply.Id, message, when);
        try
        {
            await reply.AddReactionAsync(ReminderService.BotResponseEmoji);
        }
        catch (Discord.Net.HttpException)
        {
            // No permission to react here; the reminder is set all the same.
        }
    }

    [SlashCommand("list", "Show your reminders")]
    public async Task List()
    {
        var reminders = ReminderService.GetUserReminders(Context.User.Id);
        if (reminders.Count == 0)
        {
            await RespondAsync("You have no reminders.", ephemeral: true);
            return;
        }

        await RespondAsync(embed: ReminderService.ListEmbed(Context.User.Username, Context.Guild.Id, reminders), ephemeral: true);
    }

    [SlashCommand("remove", "Remove one of your reminders, or all of them")]
    public async Task Remove(
        [Summary("number", "The number shown by /remind list; leave empty to remove all")] [MinValue(1)] int? number = null)
    {
        var removed = ReminderService.RemoveReminders(Context.User, number ?? 0);
        await RespondAsync(removed switch
        {
            -1 => "Invalid index provided.",
            0 => "You have no reminders.",
            1 => "1 reminder removed.",
            _ => $"{removed} reminders removed.",
        }, ephemeral: true);
    }

    private static DateTime ParseTime(string time)
    {
        try
        {
            return global::DiscordBot.Utils.Utils.ParseTimeFromString(time);
        }
        // A huge number: as unreadable as no number.
        catch (Exception e) when (e is OverflowException or ArgumentOutOfRangeException)
        {
            return DateTime.MinValue;
        }
    }

    private static string RefusalText(ReminderRefusal refusal) => refusal switch
    {
        ReminderRefusal.TooFar => $"Reminders can be set at most {ReminderService.MaxReminderDelay.Days} days away.",
        ReminderRefusal.TooSoon => "Reminders must be more than 30 seconds away!",
        ReminderRefusal.TooMany => "You have too many reminders! Please delete some before adding more.",
        _ => "I couldn't read that time. Try something like `1h30m` or `2 days`.",
    };
}
