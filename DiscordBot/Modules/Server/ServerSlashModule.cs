using System.Diagnostics;
using Discord.Interactions;
using Discord.WebSocket;
using DiscordBot.Services;
using DiscordBot.Settings;

namespace DiscordBot.Modules.Server;

public class ServerSlashModule : InteractionModuleBase
{
    public InteractionService InteractionService { get; set; } = null!;
    public WelcomeService WelcomeService { get; set; } = null!;
    public ServerService ServerService { get; set; } = null!;
    public BotSettings BotSettings { get; set; } = null!;

    #region Help

    [SlashCommand("help", "Shows available commands")]
    private async Task Help(string search = "")
    {
        await Context.Interaction.DeferAsync(ephemeral: true);

        var (page, embed, pages) = HelpEmbed(0, search);
        if (page >= 0 && pages > 1)
        {
            ComponentBuilder builder = new();
            builder.WithButton("Next Page", $"user_module_help_next:{page}");

            await Context.Interaction.FollowupAsync(embed: embed, ephemeral: true, components: builder.Build());
        }
        else
        {
            await Context.Interaction.FollowupAsync(embed: embed, ephemeral: true);
        }
    }

    [ComponentInteraction("user_module_help_next:*")]
    private async Task InteractionHelp(string pageString)
    {
        await Context.Interaction.DeferAsync(ephemeral: true);

        int page = int.Parse(pageString);

        var (nextPage, embed, _) = HelpEmbed(page + 1);
        ComponentBuilder builder = new();
        builder.WithButton("Next Page", $"user_module_help_next:{nextPage}");

        await Context.Interaction.ModifyOriginalResponseAsync(msg =>
        {
            msg.Components = builder.Build();
            msg.Embed = embed;
        });
    }

    /// <summary>A page of the command list, its index (-1 for a search, which has one page) and how many there are.</summary>
    private (int Page, Embed Embed, int Pages) HelpEmbed(int page, string search = "")
    {
        EmbedBuilder embedBuilder = new();
        embedBuilder.Title = "Commands";
        embedBuilder.Color = Color.LighterGrey;

        var intro = $"Most of these also work as text commands: `{BotSettings.Prefix}help` lists those. " +
                    "Right-click a member or message and pick Apps for a few more. " +
                    $"What the bot stores about you: `/privacy info` and the [privacy policy]({PrivacyService.PolicyUrl}).\n\n";
        var pages = SlashHelp.Pages(InteractionService.SlashCommands, search);
        if (search != string.Empty)
        {
            embedBuilder.WithFooter(text: pages.Count > 0 ? $"Search results for {search}" : $"No results for {search}");
            embedBuilder.Description = pages.Count > 0 ? intro + pages[0] : "No commands found";
            return (-1, embedBuilder.Build(), 1);
        }

        if (page >= pages.Count || page < 0)
            page = 0;
        embedBuilder.WithFooter(text: $"Page {page + 1} of {pages.Count}");
        embedBuilder.Description = intro + pages.ElementAtOrDefault(page);
        return (page, embedBuilder.Build(), pages.Count);
    }

    #endregion

    [SlashCommand("welcome", "An introduction to the server!")]
    public async Task SlashWelcome()
    {
        await Context.Interaction.RespondAsync(string.Empty,
            embed: WelcomeService.GetWelcomeEmbed(Context.User.Username), ephemeral: true);
    }

    [SlashCommand("ping", "Bot latency")]
    public async Task Ping()
    {
        // A reply cannot report its own round trip, so it is sent first and read back afterwards.
        var createWatch = Stopwatch.StartNew();
        await Context.Interaction.RespondAsync("Bot latency: ...", ephemeral: true);
        createWatch.Stop();

        // Both timestamps come from Discord, so local clock drift cannot skew the result. The figure
        // spans Discord receiving the command to Discord creating the reply, which is this bot's whole
        // path but excludes the invoking client's send and render.
        var interactionPart = "interaction n/a (readback failed)";
        try
        {
            var response = await Context.Interaction.GetOriginalResponseAsync();
            var roundTrip = response.CreatedAt.Subtract(Context.Interaction.CreatedAt);
            interactionPart =
                $"{roundTrip.TotalMilliseconds:F0}ms interaction (Discord-side) / bot POST {createWatch.Elapsed.TotalMilliseconds:F0}ms";
        }
        catch (Exception e)
        {
            LoggingService.LogToConsole($"[Ping] Failed to read the original response: {e.Message}", ExtendedLogSeverity.LowWarning);
        }

        await Context.Interaction.ModifyOriginalResponseAsync(m =>
            m.Content = $"Bot latency: {interactionPart} / {ServerService.GetGatewayPing()}ms gateway");
    }

    [SlashCommand("invite", "Returns the invite link for the server.")]
    public async Task ReturnInvite()
    {
        await Context.Interaction.RespondAsync(text: BotSettings.Invite, ephemeral: true);
    }

    [SlashCommand("members", "Current member count")]
    public async Task MemberCount()
    {
        await Context.Interaction.RespondAsync(
            $"We currently have {((SocketGuild)Context.Guild).MemberCount - 1} members. Let's keep on growing as the strong community we are :muscle:");
    }
}
