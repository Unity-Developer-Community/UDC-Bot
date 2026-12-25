using Discord.Interactions;
using DiscordBot.Services;

namespace DiscordBot.Modules.Server;

public class QuoteSlashModule : InteractionModuleBase<SocketInteractionContext>
{
    public QuoteService QuoteService { get; set; } = null!;
    public GatewayAccess GatewayAccess { get; set; } = null!;

    [SlashCommand("quote", "Quote a message here, from its link or ID")]
    public Task Quote([Summary("message", "A message link, or the ID of a message in this channel")] string message)
    {
        if (!QuoteService.TryParse(message, out var guildId, out var channelId, out var messageId)
            || guildId != null && guildId != Context.Guild.Id)
            return RespondAsync(QuoteService.Refusal, ephemeral: true);

        return Post(channelId ?? Context.Interaction.ChannelId!.Value, messageId, known: null);
    }

    // Discord sends the message itself with this command, so it has its text without the Message Content intent.
    [MessageCommand("Quote")]
    public Task QuoteThis(IMessage message) => Post(Context.Interaction.ChannelId!.Value, message.Id, message);

    private Task Post(ulong sourceId, ulong messageId, IMessage? known) =>
        Context.Interaction.DeferAndRunAsync("quote", async () =>
        {
            var (outcome, message, embed) = await QuoteService.QuoteAsync(Context.Guild, Context.User,
                await QuoteService.FindChannelAsync(sourceId), Context.Interaction.ChannelId!.Value, messageId, known);

            var refusal = outcome switch
            {
                QuoteOutcome.Refused => QuoteService.Refusal,
                QuoteOutcome.BotMessage => "Messages from bots can't be quoted.",
                _ when known == null && !GatewayAccess.MessageContent && message!.Content.Length == 0
                    && message.Attachments.Count == 0 =>
                    "I can't read the text of that message from a link right now. Right-click (or long-press) it and use Apps > Quote.",
                _ => null,
            };
            if (refusal != null)
            {
                await FollowupAsync(refusal, ephemeral: true);
                return;
            }

            // The first follow-up takes the place of the private "thinking" reply, so the quote is the second.
            await FollowupAsync("Quoted below.", ephemeral: true);
            await FollowupAsync(embed: embed, allowedMentions: AllowedMentions.None);
        }, ephemeral: true);
}
