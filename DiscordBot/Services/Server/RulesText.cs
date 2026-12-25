using System.Text;
using DiscordBot.Settings;

namespace DiscordBot.Services.Server;

/// <summary>The texts of the rules commands, for both their text and slash versions.</summary>
public static class RulesText
{
    public static string Global(Rules rules) => rules.Channel.First(x => x.Id == 0).Content;

    /// <summary>A channel's rules; <paramref name="globalCommand"/> is named when it has none of its own.</summary>
    public static string ForChannel(ChannelData rule, string channelName, string globalCommand) =>
        $"{rule.Header}{(rule.Content.Length > 0 ? rule.Content : $"There is no special rule for {channelName} channel.\nPlease follow global rules (you can get them by typing `{globalCommand}`)")}";

    /// <summary>One line per channel the rules describe.</summary>
    public static async Task<string> ChannelList(Rules rules, IGuild guild)
    {
        var sb = new StringBuilder();
        foreach (var c in rules.Channel)
            sb.Append((await guild.GetTextChannelAsync(c.Id))?.Mention).Append(" - ").Append(c.Header).Append("\n");
        return sb.ToString();
    }
}
