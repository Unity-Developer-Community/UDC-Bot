using Discord.Interactions;

namespace DiscordBot.Modules.Code;

[Group("tip", "Prepared answers, for moderators and tip helpers")]
public class TipSlashModule : InteractionModuleBase<SocketInteractionContext>
{
    private const string NotAllowed = "Only moderators and tip helpers can use the tips.";

    public TipService TipService { get; set; } = null!;

    [SlashCommand("find", "Post the tips that match the keywords")]
    public async Task Find([Summary("keywords", "Keywords, separated by spaces or commas")] string keywords)
    {
        if (!TipService.CanUseTips(Context.User))
        {
            await RespondAsync(NotAllowed, ephemeral: true);
            return;
        }

        var tips = TipService.GetTips(string.Join(",", Split(keywords)));
        if (tips.Count == 0)
        {
            await RespondAsync("No tips for the keywords provided were found.", ephemeral: true);
            return;
        }

        await Context.Interaction.DeferAndRunAsync("tip find", async () =>
        {
            foreach (var (card, attachments) in TipService.Reply(tips))
            {
                if (attachments.Count > 0)
                    await FollowupWithFilesAsync(attachments, embed: card);
                else
                    await FollowupAsync(embed: card);
            }

            if (tips.Count > 1)
                await FollowupAsync($"-# Tip ID {string.Join(" ", tips.Select(t => t.Id))}");
            await TipService.CommitTipDatabase();
        });
    }

    [SlashCommand("list", "List the tips and their keywords, only for you")]
    public async Task List([Summary("keywords", "Only tips with all of these keywords")] string keywords = "")
    {
        if (!TipService.CanUseTips(Context.User))
        {
            await RespondAsync(NotAllowed, ephemeral: true);
            return;
        }

        await Context.Interaction.DeferAndRunAsync("tip list", async () =>
        {
            var listing = TipService.List(Split(keywords));
            if (listing.Refusal != null || listing.Pages.Count == 0)
            {
                await FollowupAsync(listing.Refusal ?? "There are no tips yet.", ephemeral: true);
                return;
            }

            foreach (var (text, embed) in listing.Pages)
                await FollowupAsync(text, embed: embed, ephemeral: true);
        }, ephemeral: true);
    }

    private static string[] Split(string keywords) =>
        keywords.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
}
