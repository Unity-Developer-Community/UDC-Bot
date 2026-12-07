using DiscordBot.Domain;
using DiscordBot.Services.Fun.Casino;

namespace DiscordBot.Tests.Services;

public class TransactionFormatterTests
{
    private readonly TransactionFormatter _formatter = new();

    private static Func<string, string?> Names(params (string Id, string Name)[] members) =>
        id => members.FirstOrDefault(m => m.Id == id).Name;

    private static TokenTransaction Gift(long amount, string partnerKey, string partnerId) =>
        TokenTransaction.Create("1", amount, TransactionKind.Gift, new Dictionary<string, string> { [partnerKey] = partnerId });

    [Fact]
    public void AGiftReceived_NamesTheSender()
    {
        var (emoji, title, _) = _formatter.Format(Gift(50, "from", "2"), Names(("2", "Grace")));

        Assert.Equal("🎁", emoji);
        Assert.Equal("Gift from Grace", title);
    }

    [Fact]
    public void AGiftSent_NamesTheRecipient()
    {
        var (_, title, _) = _formatter.Format(Gift(-50, "to", "2"), Names(("2", "Grace")));

        Assert.Equal("Gift to Grace", title);
    }

    [Fact]
    public void AGiftWhosePartnerIsNotInTheGuild_GetsTheFallbackTitle()
    {
        var received = _formatter.Format(Gift(50, "from", "2"), Names());
        var sent = _formatter.Format(Gift(-50, "to", "2"), Names());

        Assert.Equal("Gift Received", received.title);
        Assert.Equal("Gift Sent", sent.title);
    }

    [Fact]
    public void AnAdminChange_NamesTheAdminOnlyWhenKnown()
    {
        var add = TokenTransaction.Create("1", 100, TransactionKind.Admin, new Dictionary<string, string> { ["admin"] = "9", ["action"] = "add" });
        var set = TokenTransaction.Create("1", 100, TransactionKind.Admin, new Dictionary<string, string> { ["admin"] = "9", ["action"] = "set" });

        Assert.Equal("Tokens Added by Admin Root", _formatter.Format(add, Names(("9", "Root"))).title);
        Assert.Equal("Tokens Added", _formatter.Format(add, Names()).title);
        var (_, setTitle, setDescription) = _formatter.Format(set, Names());
        Assert.Equal("Tokens Set", setTitle);
        Assert.Equal("This overrides past transactions", setDescription);
    }

    [Fact]
    public void AGameRow_NeedsNoName()
    {
        var won = TokenTransaction.Create("1", 20, TransactionKind.Game, new Dictionary<string, string> { ["game"] = "blackjack" });
        var lost = TokenTransaction.Create("1", -20, TransactionKind.Game, new Dictionary<string, string> { ["game"] = "SLOTS" });

        var (wonEmoji, wonTitle, _) = _formatter.Format(won, Names());
        var (lostEmoji, lostTitle, _) = _formatter.Format(lost, Names());
        Assert.Equal(("📈", "Won Blackjack"), (wonEmoji, wonTitle));
        Assert.Equal(("📉", "Lost Slots"), (lostEmoji, lostTitle));
    }

    [Fact]
    public void TheUserPrefix_UsesTheLookupAndFallsBackToUnknownUser()
    {
        var daily = TokenTransaction.Create("1", 100, TransactionKind.DailyReward);

        Assert.Equal("Ada: Daily Reward", _formatter.Format(daily, Names(("1", "Ada")), showUserInfo: true).title);
        Assert.Equal("Unknown User: Daily Reward", _formatter.Format(daily, Names(), showUserInfo: true).title);
    }
}
