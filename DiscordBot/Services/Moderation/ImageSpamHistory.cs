namespace DiscordBot.Services.Moderation;

/// <summary>One earlier message of the member, reduced to what the alert shows.</summary>
public sealed record HistoryMessage(
    ulong ChannelId,
    ulong MessageId,
    DateTimeOffset At,
    string Content,
    int AttachmentCount = 0,
    int EmbedCount = 0,
    int StickerCount = 0);

/// <summary>
/// The outcome of the message history lookup: the approximate total and the newest messages from public channels, or
/// the reason it failed. <see cref="NotPublic"/> counts the messages found elsewhere, which are never quoted. Nothing is
/// stored; the lookup runs once when the guard triggers.
/// </summary>
public sealed record HistorySearch(int Total, IReadOnlyList<HistoryMessage> Messages, string? UnavailableReason = null, int NotPublic = 0)
{
    public static HistorySearch Unavailable(string reason) => new(0, [], reason);
}

/// <summary>Turns a <see cref="HistorySearch"/> into the lines shown on the AutoMod alert.</summary>
public static class ImageSpamHistory
{
    /// <summary>How many recent messages are quoted.</summary>
    public const int MaxExcerpts = 4;
    /// <summary>How many messages the search asks for, Discord's maximum: only those from public channels are quoted.</summary>
    public const int SearchLimit = 25;
    /// <summary>How every quoted line starts, which is how a handled alert finds them to remove.</summary>
    public const string QuotePrefix = "- <#";
    /// <summary>How far back a message still counts as recent.</summary>
    public const int RecentDays = 365;
    public const int MaxExcerptLength = 80;
    private const int MaxLineLength = 280;

    /// <summary>
    /// The search result with only the messages from public channels. A thread is taken from the search's own thread list
    /// first: archived threads are often not in the client's cache.
    /// </summary>
    public static HistorySearch PublicOnly(int total, IReadOnlyList<HistoryMessage> found, IEnumerable<IThreadChannel> threads,
        Func<ulong, IChannel?> getChannel, Func<IChannel?, bool> isPublic)
    {
        var shown = found
            .Where(m => isPublic((IChannel?)threads.FirstOrDefault(t => t.Id == m.ChannelId) ?? getChannel(m.ChannelId)))
            .ToList();
        return new HistorySearch(total, shown, NotPublic: found.Count - shown.Count);
    }

    public static IReadOnlyList<string> Lines(HistorySearch search, DateTimeOffset now, ulong guildId)
    {
        if (search.UnavailableReason != null)
            return [$"**Message history**\nHistory unavailable: {search.UnavailableReason}"];

        var lines = new List<string> { "**Message history**" };
        var newest = search.Messages.OrderByDescending(m => m.At).ToList();
        var found = newest.Count + search.NotPublic;
        if (search.Total <= 0 && found == 0)
        {
            lines.Add("No earlier messages");
            return lines;
        }

        var total = Math.Max(search.Total, found);
        lines.Add($"~{total} earlier message{(total == 1 ? "" : "s")}");
        if (newest.Count > 0)
            lines.Add($"Last post: {Relative(newest[0].At)}");
        else if (search.NotPublic > 0)
        {
            lines.Add("The recent messages aren't in public channels");
            return lines;
        }

        var cutoff = now.AddDays(-RecentDays);
        var recent = newest.Where(m => m.At >= cutoff).Take(MaxExcerpts).ToList();
        if (recent.Count == 0)
        {
            lines.Add(search.NotPublic > 0 ? "Nothing in public channels in the last 12 months" : "Nothing in the last 12 months");
            return lines;
        }
        lines.AddRange(recent.Select(m => Excerpt(m, guildId)));
        return lines;
    }

    private static string Relative(DateTimeOffset time) => $"<t:{time.ToUnixTimeSeconds()}:R>";

    private static string Excerpt(HistoryMessage message, ulong guildId)
    {
        var line = $"{QuotePrefix}{message.ChannelId}> · {Relative(message.At)} · {Preview(message)}";
        var jump = $" · [jump](https://discord.com/channels/{guildId}/{message.ChannelId}/{message.MessageId})";
        return line.Length + jump.Length <= MaxLineLength ? line + jump : line;
    }

    private static string Preview(HistoryMessage message)
    {
        var text = string.Join(' ', message.Content.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (text.Length > 0)
            return Format.Sanitize(AuditCard.Fit(text, MaxExcerptLength, "…"));
        if (message.AttachmentCount > 0)
            return $"[{message.AttachmentCount} attachment{(message.AttachmentCount == 1 ? "" : "s")}]";
        if (message.EmbedCount > 0)
            return "[embed]";
        return message.StickerCount > 0 ? "[sticker]" : "[no text]";
    }
}
