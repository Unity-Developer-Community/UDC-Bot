using System.IO;
using System.Text;
using Discord.Interactions;
using DiscordBot.Services;
using DiscordBot.Settings;

namespace DiscordBot.Modules;

[Group("privacy", "What the bot stores about you, and how to export or delete it")]
public class PrivacySlashModule : InteractionModuleBase<SocketInteractionContext>
{
    private const string ConfirmId = "privacy_delete";
    private const string CancelId = "privacy_cancel";

    public PrivacyService PrivacyService { get; set; } = null!;
    public BotSettings Settings { get; set; } = null!;
    public ILoggingService LoggingService { get; set; } = null!;

    [SlashCommand("info", "What the bot stores about you, and for how long")]
    public async Task Info() => await RespondAsync(embed: InfoEmbed(Settings), ephemeral: true);

    internal static Embed InfoEmbed(BotSettings settings) => new EmbedBuilder()
        .WithTitle("What UDC-Bot stores about you")
        .WithColor(Color.Blue)
        .WithDescription($"The full text is in the [privacy policy]({PrivacyService.PolicyUrl}).")
        .AddField("Your profile", "Your user ID, XP, level and karma, and your city and birthday if you set them.")
        .AddField("Casino and badges", "Your token balance and transactions, your badges, and your ID on gifts, badges and token changes you made.")
        .AddField("Reminders", "Your pending reminders.")
        .AddField("Logs", $"Moderation logs in Discord (edited and deleted messages, spam reports, joins, leaves, name changes) and the bot's log files. {LogsExpire(settings)}")
        .AddField("If you leave", settings.MemberDataRetention is { Enabled: true, DryRun: false }
            ? $"Your stored data is deleted {settings.MemberDataRetention.DaysAfterLeaving} days after the bot sees that you left."
            : "Your stored data stays until you delete it: use `/privacy delete` before you leave.")
        .AddField("Your choices", "`/privacy export` sends you a file with everything above except the logs. `/privacy delete` deletes it.")
        .Build();

    /// <summary>Only promises what is switched on.</summary>
    private static string LogsExpire(BotSettings settings) => settings.LogRetention is { Enabled: true, DryRun: false }
        ? $"They are deleted after {settings.LogRetention.Days} days."
        : $"The files are deleted after {settings.LogRetention.Days} days.";

    [SlashCommand("export", "Get a file with everything the bot stores about you")]
    public async Task Export()
    {
        await DeferAsync(ephemeral: true);
        try
        {
            using var file = new MemoryStream(Encoding.UTF8.GetBytes(await PrivacyService.ExportAsync(Context.User.Id)));
            await FollowupWithFileAsync(file, "udc-bot-data.json",
                "This is everything the bot stores about you, except logs and database backups.", ephemeral: true);
        }
        catch (Exception e)
        {
            await LoggingService.Log(LogBehaviour.Console | LogBehaviour.File, $"Privacy export failed: {Services.Logging.LoggingService.Describe(e)}", ExtendedLogSeverity.Error);
            await FollowupAsync("❌ I couldn't put your data together. Please try again later.", ephemeral: true);
        }
    }

    [SlashCommand("delete", "Delete everything the bot stores about you")]
    public async Task Delete()
    {
        var buttons = new ComponentBuilder()
            .WithButton("Delete my data", $"{ConfirmId}:{Context.User.Id}", ButtonStyle.Danger)
            .WithButton("Cancel", $"{CancelId}:{Context.User.Id}", ButtonStyle.Secondary)
            .Build();
        await RespondAsync(embed: DeleteWarning(Settings), components: buttons, ephemeral: true);
    }

    internal static Embed DeleteWarning(BotSettings settings)
    {
        var days = settings.Casino.GiftMinAccountAgeDays;
        var giftLimit = days > 0 ? $"- A new casino account can't gift tokens for its first {days} days.\n" : "";
        return new EmbedBuilder()
            .WithTitle("Delete your data?")
            .WithColor(Color.Red)
            .WithDescription(
                "This deletes your XP, level, karma, city, birthday, casino balance and transactions, badges and reminders. " +
                "**It can't be undone**, and nobody can give your progress back.\n\n" +
                "- Finish any open casino game first.\n" +
                giftLimit +
                "- Other members keep their own history, without your ID in it.\n" +
                $"- Logs and database backups that mention you are not changed. {LogsExpire(settings)}\n" +
                "- If you keep chatting, you start again from zero: the bot stores XP for active members.\n\n" +
                "You can get a copy first with `/privacy export`.")
            .Build();
    }

    [ComponentInteraction($"{ConfirmId}:*", ignoreGroupNames: true)]
    public async Task ConfirmDelete(string ownerId)
    {
        if (!await CheckOwnerAsync(ownerId))
            return;

        await DeferAsync(ephemeral: true);
        // The button goes first: a second click must not start another run.
        await ReplaceAsync("Deleting your data…");
        try
        {
            var erased = await PrivacyService.EraseOnRequestAsync(Context.User.Id);
            await ReplaceAsync(erased.Nothing ? "The bot had nothing stored about you." : $"✅ Deleted: {PrivacyService.Summary(erased)}.");
        }
        catch (Exception e)
        {
            // The member is answered first, so that the answer doesn't depend on the log.
            try
            {
                await ReplaceAsync("❌ I couldn't delete all of your data. Please run `/privacy delete` again; if it keeps failing, tell a moderator.");
            }
            finally
            {
                await LoggingService.LogChannelAndFile($"Privacy deletion failed: {Services.Logging.LoggingService.Describe(e)}", ExtendedLogSeverity.Error);
            }
        }
    }

    [ComponentInteraction($"{CancelId}:*", ignoreGroupNames: true)]
    public async Task CancelDelete(string ownerId)
    {
        if (!await CheckOwnerAsync(ownerId))
            return;
        await DeferAsync(ephemeral: true);
        await ReplaceAsync("Nothing was deleted.");
    }

    /// <summary>The message is only shown to its owner; this holds even if the button ends up elsewhere.</summary>
    private async Task<bool> CheckOwnerAsync(string ownerId)
    {
        if (IsOwner(ownerId, Context.User.Id))
            return true;
        await RespondAsync("This button isn't yours. Use `/privacy delete` for your own data.", ephemeral: true);
        return false;
    }

    internal static bool IsOwner(string ownerId, ulong userId) => ulong.TryParse(ownerId, out var id) && id == userId;

    private Task ReplaceAsync(string text) => ModifyOriginalResponseAsync(m =>
    {
        m.Content = text;
        m.Embeds = Array.Empty<Embed>();
        m.Components = new ComponentBuilder().Build();
    });
}
