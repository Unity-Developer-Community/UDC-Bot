using DiscordBot.Domain;

namespace DiscordBot.Services.Fun.Casino;

/// <summary>
/// The title and wording of a history row, shared by the Discord history and the web casino's. Names come from
/// <c>displayNameOf</c> (a user ID to a display name, <c>null</c> when the member is not in the guild), so the web, which has no
/// guild cache, passes the names the bot stored.
/// </summary>
public class TransactionFormatter
{
    public (string emoji, string title, string description) Format(
        TokenTransaction transaction, Func<string, string?> displayNameOf, bool showUserInfo = false)
    {
        var (emoji, title, description) = transaction.Kind switch
        {
            TransactionKind.TokenInitialisation => ("🎯", "Account Created", ""),
            TransactionKind.DailyReward => ("📅", "Daily Reward", ""),
            TransactionKind.Gift => FormatGift(transaction, displayNameOf),
            TransactionKind.Game => FormatGame(transaction),
            TransactionKind.Admin => FormatAdmin(transaction, displayNameOf),
            _ => ("❓", transaction.TransactionType, "")
        };

        if (showUserInfo)
        {
            var username = displayNameOf(transaction.UserID) ?? "Unknown User";
            return (emoji, $"{username}: {title}", description);
        }

        return (emoji, title, description);
    }

    private static (string emoji, string title, string description) FormatGift(
        TokenTransaction transaction, Func<string, string?> displayNameOf)
    {
        string? name = null;
        var userId = transaction.Details?.GetValueOrDefault(transaction.Amount >= 0 ? "from" : "to");
        if (userId != null) name = displayNameOf(userId);

        string title = transaction.Amount > 0 ? "Gift Received" : "Gift Sent";
        if (name != null) title = transaction.Amount > 0 ? $"Gift from {name}" : $"Gift to {name}";

        return ("🎁", title, "");
    }

    private static (string emoji, string title, string description) FormatGame(TokenTransaction transaction)
    {
        var gameName = transaction.Details?.GetValueOrDefault("game");

        string emoji = transaction.Amount >= 0 ? "📈" : "📉";
        string title = transaction.Amount >= 0 ? "Won" : "Lost";
        if (gameName != null) title += $" {CapitalizeFirst(gameName)}";

        return (emoji, title, "");
    }

    private static (string emoji, string title, string description) FormatAdmin(
        TokenTransaction transaction, Func<string, string?> displayNameOf)
    {
        var adminId = transaction.Details?.GetValueOrDefault("admin");
        var action = transaction.Details?.GetValueOrDefault("action");
        string? adminName = null;
        if (adminId != null) adminName = displayNameOf(adminId);

        string title = action switch
        {
            "add" => "Tokens Added",
            "set" => "Tokens Set",
            _ => $"UNKNOWN ACTION: {action}"
        };
        string description = action switch
        {
            "set" => "This overrides past transactions",
            _ => ""
        };

        if (adminName != null) title += $" by Admin {adminName}";

        return ("⚙️", title, description);
    }

    private static string CapitalizeFirst(string input)
    {
        if (string.IsNullOrEmpty(input))
            return input;
        return char.ToUpper(input[0]) + input[1..].ToLower();
    }
}
