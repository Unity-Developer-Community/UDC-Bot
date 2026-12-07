using CasinoWeb.Data;
using CasinoWeb.Tables;

namespace CasinoWeb.Tests.Tables;

/// <summary>The keys and numbers each game's tables are saved and played under: the rows already saved fix them.</summary>
public sealed class TableKindsTests
{
    [Theory]
    [InlineData(TableGameKind.Poker, "poker:3", "poker:3:12", "WebPoker")]
    [InlineData(TableGameKind.Blackjack, "bjtable:3", "bjtable:3:12", "WebBlackjackTable")]
    [InlineData(TableGameKind.RockPaperScissors, "rps:3", "rps:3:12", "WebRps")]
    public void Each_game_has_its_own_game_key_bet_key_and_log_prefix(TableGameKind kind, string game, string bet, string log)
    {
        Assert.Equal(game, GameKeys.Table(kind, 3));
        Assert.Equal(bet, StakeKeys.Table(kind, 3, 12));
        Assert.Equal(log, TableKinds.LogPrefix(kind));
        Assert.True(GameKeys.TryParseTable(game, out var parsedKind, out var tableId));
        Assert.Equal((kind, 3), (parsedKind, tableId));
    }

    [Theory]
    [InlineData("poker:3:12")]
    [InlineData("poker:")]
    [InlineData("poker:x")]
    [InlineData("poker:03")]
    [InlineData("poker:-3")]
    [InlineData("bjtable:3:1")]
    [InlineData("rps:3 ")]
    [InlineData("blackjack:9d6b4a2e-0000-0000-0000-000000000001")]
    [InlineData("slots-offer:3")]
    [InlineData("")]
    public void Any_other_key_is_not_a_table(string key)
    {
        Assert.False(GameKeys.TryParseTable(key, out _, out _));
    }

    [Fact]
    public void Every_game_offers_its_stakes()
    {
        Assert.Equal([new TableStakes(1, 2), new TableStakes(5, 10), new TableStakes(25, 50)], TableKinds.Presets(TableGameKind.Poker));
        Assert.Equal([new TableStakes(0, 10), new TableStakes(0, 50), new TableStakes(0, 250)], TableKinds.Presets(TableGameKind.Blackjack));
        Assert.Equal([new TableStakes(0, 10), new TableStakes(0, 50), new TableStakes(0, 250)], TableKinds.Presets(TableGameKind.RockPaperScissors));
        Assert.Equal(new TableStakes(5, 10), TableKinds.FindStakes(TableGameKind.Poker, 10));
        Assert.Null(TableKinds.FindStakes(TableGameKind.Poker, 7));
        Assert.Equal(new TableStakes(0, 50), TableKinds.FindStakes(TableGameKind.Blackjack, 50));
        Assert.Null(TableKinds.FindStakes(TableGameKind.Blackjack, 2));
        Assert.Equal(new TableStakes(0, 10), TableKinds.FindStakes(TableGameKind.RockPaperScissors, 10));
        Assert.Null(TableKinds.FindStakes(TableGameKind.RockPaperScissors, 7));
    }

    [Fact]
    public void Rock_paper_scissors_asks_one_bet_to_sit_commits_one_and_seats_two()
    {
        var stakes = new TableStakes(0, 50);

        Assert.Equal((50, 50), (TableKinds.MinBalance(TableGameKind.RockPaperScissors, stakes), TableKinds.MaxStake(TableGameKind.RockPaperScissors, stakes)));
        var game = new RpsTableGame(stakes);
        Assert.Equal((2, 2, TableGameKind.RockPaperScissors, "Rock Paper Scissors"), (RpsTableGame.Seats, game.MinPlayers, game.Kind, game.Name));
    }

    [Fact]
    public void Blackjack_asks_one_bet_to_sit_commits_two_at_most_and_seats_six()
    {
        var stakes = new TableStakes(0, 50);

        Assert.Equal((50, 100), (TableKinds.MinBalance(TableGameKind.Blackjack, stakes), TableKinds.MaxStake(TableGameKind.Blackjack, stakes)));
        var game = new BlackjackTableGame(stakes);
        Assert.Equal((6, 1, TableGameKind.Blackjack, "Blackjack"), (BlackjackTableGame.Seats, game.MinPlayers, game.Kind, game.Name));
    }

    [Fact]
    public void Poker_asks_ten_big_blinds_to_sit_and_commits_a_hundred_at_most()
    {
        var stakes = new TableStakes(5, 10);

        Assert.Equal((100, 1000), (TableKinds.MinBalance(TableGameKind.Poker, stakes), TableKinds.MaxStake(TableGameKind.Poker, stakes)));
        Assert.Equal((6, 2), (PokerTableGame.Seats, new PokerTableGame(stakes).MinPlayers));
    }
}
