using Discord.Interactions;

namespace DiscordBot.Services;

/// <summary>The list <c>/help</c> shows, made from the registered slash commands.</summary>
public static class SlashHelp
{
    private const int PageLength = 1500;

    /// <summary>
    /// One line per slash command any member can use whose name contains <paramref name="search"/>, in pages.
    /// Empty when nothing matches.
    /// </summary>
    public static List<string> Pages(IEnumerable<SlashCommandInfo> commands, string search = "")
    {
        var lines = commands
            .Where(command => !IsRestricted(command))
            .Select(command => (Name: FullName(command), command.Description))
            .Where(command => command.Name.Contains(search.Trim().TrimStart('/'), StringComparison.OrdinalIgnoreCase))
            .OrderBy(command => command.Name, StringComparer.Ordinal)
            .Select(command => $"`/{command.Name}` : {command.Description}")
            .ToList();
        return lines.Count == 0 ? [] : string.Join('\n', lines).MessageSplit(PageLength);
    }

    private static bool IsRestricted(SlashCommandInfo command)
    {
        for (var module = command.Module; module != null; module = module.Parent)
            if (module.DefaultMemberPermissions != null)
                return true;
        return command.DefaultMemberPermissions != null;
    }

    private static string FullName(SlashCommandInfo command)
    {
        var name = command.Name;
        for (var module = command.Module; module != null; module = module.Parent)
            if (module.IsSlashGroup)
                name = $"{module.SlashGroupName} {name}";
        return name;
    }
}
