using System.IO;
using Discord.Commands;
using DiscordBot.Attributes;
using DiscordBot.Services;
using DiscordBot.Services.Moderation;

// ReSharper disable all UnusedMember.Local
namespace DiscordBot.Modules.Code;

public class TipModule : ModuleBase
{
    public BotDeletionRegistry BotDeletions { get; set; } = null!;
    #region Dependency Injection

    public CommandHandlingService CommandHandlingService { get; set; } = null!;
    public TipService TipService { get; set; } = null!;

    #endregion

    [Command("Tip")]
    [Summary("Find and provide pre-authored tips (images or text) by their keywords.")]
    /* removing [RequireModerator] for custom check */
    public async Task Tip(params string[] keywords)
    {
        var user = Context.Message.Author;
        if (!TipService.CanUseTips(user))
            return;

        var terms = string.Join(",", keywords);
        var tips = TipService.GetTips(terms);
        if (tips.Count == 0)
        {
            await ReplyAsync("No tips for the keywords provided were found.").DeleteAfterSeconds(5)!;
            return;
        }

        foreach (var (card, attachments) in TipService.Reply(tips))
        {
            if (attachments.Count > 0)
                await Context.Channel.SendFilesAsync(attachments, embed: card);
            else
                await ReplyAsync(embed: card);
        }

        if (tips.Count > 1)
        {
            var ids = string.Join(" ", tips.Select(t => t.Id.ToString()).ToArray());
            await ReplyAsync($"-# Tip ID {ids}");
        }

        await Context.Message.DeleteCommandMessageAsync(BotDeletions);
        await TipService.CommitTipDatabase();
    }

    [Command("AddTip")]
    [Summary("Add a tip to the database.")]
    [RequireModerator]
    public async Task AddTip(string keywords, string content = "")
    {
        await TipService.AddTip(Context.Message, keywords, content);
    }

    [Command("RemoveTip")]
    [Summary("Remove a tip from the database.")]
    [RequireModerator]
    public async Task RemoveTip(ulong tipId)
    {
        Tip? tip = TipService.GetTip(tipId);
        if (tip == null)
        {
            await Context.Channel.SendMessageAsync("No such tip found to be removed.").DeleteAfterSeconds(5)!;
            return;
        }

        await TipService.RemoveTip(Context.Message, tip);
    }

    [Command("ReplaceTip")]
    [Summary("Replace image content of an existing tip in the database.")]
    [RequireModerator]
    public async Task ReplaceTip(ulong tipId, string content = "")
    {
        Tip? tip = TipService.GetTip(tipId);
        if (tip == null)
        {
            await Context.Channel.SendMessageAsync("No such tip found to be replaced.").DeleteAfterSeconds(5)!;
            return;
        }

        await TipService.ReplaceTip(Context.Message, tip, content);
    }

    [Command("ReloadTips")]
    [Summary("Reload the database of tips.")]
    [RequireModerator]
    public async Task ReloadTipDatabase()
    {
        // rare usage, but in case someone with a shell decides
        // to edit the json for debugging/expansion reasons...
        await TipService.ReloadTipDatabase();
        await ReplyAsync("Tip index reloaded.");
    }

    [Command("ListTips")]
    [Summary("List available tips by their keywords.")]
    /* removing [RequireModerator] for custom check */
    public async Task ListTips(params string[] keywords)
    {
        var user = Context.Message.Author;
        if (!TipService.CanUseTips(user))
            return;

        var listing = TipService.List(keywords ?? []);
        if (listing.Refusal != null)
        {
            await ReplyAsync(listing.Refusal).DeleteAfterSeconds(5)!;
            return;
        }

        for (var i = 0; i < listing.Pages.Count; i++)
        {
            var (text, embed) = listing.Pages[i];
            if (i > 0)
                await Task.Delay(embed != null ? 1500 : 500);
            await ReplyAsync(text, embed: embed, allowedMentions: AllowedMentions.None);
        }
    }

    #region CommandList
    [Command("TipHelp")]
    [Alias("TipsHelp")]
    [Summary("Shows available tip database commands.")]
    public async Task TipHelp()
    {
        // NOTE: skips the RequireModerator commands, so nearly an empty list
        foreach (var message in CommandHandlingService.GetCommandListMessages("TipModule", true, true, false))
        {
            await ReplyAsync(message);
        }
    }
    #endregion

}
