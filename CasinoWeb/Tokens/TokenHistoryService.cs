using System.Globalization;
using DiscordBot.Domain;
using DiscordBot.Services;
using DiscordBot.Services.Fun.Casino;

namespace CasinoWeb.Tokens;

/// <param name="Id">The row's ID: the next page starts below the last one's.</param>
public sealed record HistoryRow(int Id, string Emoji, string Title, string Description, long Amount, DateTimeOffset CreatedAt);

public sealed record HistoryPage(IReadOnlyList<HistoryRow> Rows, bool HasMore);

/// <summary>
/// A member's token history as <c>/casino tokens history</c> words it: the title, the emoji and the description come from the
/// bot's <see cref="TransactionFormatter"/>, with the names the bot stored. A partner or admin with no name (no account, or no
/// longer in the guild) gets the formatter's fallback wording.
/// </summary>
public sealed class TokenHistoryService(ICasinoDatabase database, TransactionFormatter formatter, MemberDirectory members)
{
    public const int PageSize = 20;

    /// <summary>
    /// The rows below <paramref name="beforeId"/> (the newest when <c>null</c>), newest first. Paged by ID, so a row added
    /// between two pages is never repeated or skipped.
    /// </summary>
    public async Task<HistoryPage> GetPageAsync(ulong userId, int? beforeId)
    {
        var repo = database.CasinoQuery ?? throw new InvalidOperationException("Casino database is not available");
        // One more than a page tells whether there is a next one.
        var rows = await repo.GetUserTransactionsBefore(userId.ToString(CultureInfo.InvariantCulture), beforeId ?? int.MaxValue, PageSize + 1);
        var page = rows.Take(PageSize).ToList();

        var names = await members.NamesAsync(page.SelectMany(PartnerIds));
        return new HistoryPage(
            [.. page.Select(row =>
            {
                var (emoji, title, description) = formatter.Format(row, id => names.GetValueOrDefault(id));
                // The database holds UTC without a zone.
                var at = new DateTimeOffset(DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc));
                return new HistoryRow(row.Id, emoji, title, description, row.Amount, at);
            })],
            rows.Count > PageSize);
    }

    private static IEnumerable<string> PartnerIds(TokenTransaction row) =>
        new[] { "from", "to", "admin" }.Select(key => row.Details?.GetValueOrDefault(key)).OfType<string>();
}
