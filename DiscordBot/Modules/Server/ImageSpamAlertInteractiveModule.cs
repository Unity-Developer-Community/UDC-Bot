using Discord.Interactions;
using Discord.Net;
using DiscordBot.Services.Moderation;

namespace DiscordBot.Modules.Server;

public class ImageSpamAlertInteractiveModule : InteractionModuleBase
{
    public ImageSpamAlertService AlertService { get; set; } = null!;

    /// <summary>The Ignored, Banned and Unmuted (false positive) buttons, which only record what a moderator did by hand, of the AutoMod image spam alert.</summary>
    [ComponentInteraction(ImageSpamAlertIds.Prefix + ":*:*")]
    public async Task Act()
    {
        if (Context.Interaction is not IComponentInteraction component
            || !ImageSpamAlertIds.TryParse(component.Data.CustomId, out var action, out var userId))
        {
            await RespondAsync("I don't know that button.", ephemeral: true);
            return;
        }
        if (Context.User is not IGuildUser clicker)
        {
            await RespondAsync("This only works in the server.", ephemeral: true);
            return;
        }

        // Acknowledge right away; the card edit below follows up on the deferred response.
        await DeferAsync();
        var outcome = AlertService.Handle(action, userId, clicker, component.Message);
        if (outcome.ClosedCard != null)
        {
            try
            {
                await ModifyOriginalResponseAsync(m =>
                {
                    m.Components = outcome.ClosedCard;
                    m.Flags = MessageFlags.ComponentsV2;
                    m.AllowedMentions = AllowedMentions.None;
                });
            }
            catch (Exception e)
            {
                // The alert stays marked as handled, so say so rather than leave the moderator guessing.
                LoggingService.LogToConsole($"[ImageSpamAlert] Couldn't update the alert card: {e}", ExtendedLogSeverity.Warning);
                var reason = e is HttpException http ? $"{(int)http.HttpCode} {http.Reason}".TrimEnd() : e.Message;
                await FollowupAsync($"Marked ({outcome.ResultText}), but I couldn't update the card: {reason}", ephemeral: true,
                    allowedMentions: AllowedMentions.None);
            }
        }
        else
        {
            await FollowupAsync(outcome.Error, ephemeral: true, allowedMentions: AllowedMentions.None);
        }
    }
}
