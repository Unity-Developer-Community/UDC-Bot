using Discord.Commands;
using DiscordBot.Services;
using DiscordBot.Services.Moderation;

namespace DiscordBot.Modules.Utils;

// Allows UserModule !help to show commands from this module
[Group("UserModule"), Alias("")]
public class AirportModule : ModuleBase
{
    public BotDeletionRegistry BotDeletions { get; set; } = null!;
    #region Dependency Injection

    public AirportService AirportService { get; set; } = null!;

    #endregion // Dependency Injection

    #region API Results

    public class FlightResults
    {
        public string iata { get; set; } = string.Empty;
        public string fs { get; set; } = string.Empty;
        public string name { get; set; } = string.Empty;
    }

    public class FlightRoot
    {
        public List<FlightResults> data { get; set; } = [];
    }

    #endregion // API Results

    #region Commands

    [Command("Fly")]
    [Summary("Fly to a city")]
    public async Task FlyTo(string from, string to)
    {
        // Make sure command is in Bot-Commands or OffTopic
        if (AirportService.ChannelRefusal(Context.Channel.Id) is { } refusal)
        {
            await (ReplyAsync(refusal).DeleteAfterSeconds(5f) ?? Task.CompletedTask);
            await Context.Message.DeleteCommandMessageAsync(BotDeletions, TimeSpan.FromSeconds(2));
            return;
        }

        IUserMessage? msg = null;
        var failedFor = await AirportService.FindFlightAsync(from, to, async card =>
        {
            if (msg == null)
                msg = await ReplyAsync(string.Empty, false, card);
            else
                await msg.ModifyAsync(x => x.Embed = card);
        });
        if (failedFor is { } delay && msg != null)
            await (msg.DeleteAfterSeconds(delay.TotalSeconds) ?? Task.CompletedTask);
    }

    #endregion // Commands

}