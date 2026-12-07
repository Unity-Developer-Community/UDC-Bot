namespace CasinoWeb.Tables;

/// <summary>The games a table can play. The saved tables and keys name them, so an existing value is never renumbered or renamed.</summary>
public enum TableGameKind
{
    Poker,
    Blackjack,
    RockPaperScissors,
}

/// <summary>What <see cref="TableService"/> and the hub need to know about a kind before any table of it exists.</summary>
public static class TableKinds
{
    private static readonly IReadOnlyList<TableStakes> PokerPresets = [new(1, 2), new(5, 10), new(25, 50)];

    // One bet per hand, kept as the big blind (no small blind) so a saved table's stakes keep one shape.
    private static readonly IReadOnlyList<TableStakes> BlackjackPresets = [new(0, 10), new(0, 50), new(0, 250)];

    // The same three bets as blackjack: one bet per hand, kept as the big blind.
    private static readonly IReadOnlyList<TableStakes> RpsPresets = [new(0, 10), new(0, 50), new(0, 250)];

    /// <summary>The stakes a table of this kind can be created with.</summary>
    public static IReadOnlyList<TableStakes> Presets(TableGameKind kind) => kind switch
    {
        TableGameKind.Poker => PokerPresets,
        TableGameKind.Blackjack => BlackjackPresets,
        TableGameKind.RockPaperScissors => RpsPresets,
        _ => [],
    };

    /// <summary>The preset that has this big blind (the bet of the games with one bet per hand), or <c>null</c>.</summary>
    public static TableStakes? FindStakes(TableGameKind kind, long bigBlind) => Presets(kind).FirstOrDefault(p => p.BigBlind == bigBlind);

    /// <summary>The balance needed to sit and to be dealt into a hand at a table with these stakes.</summary>
    public static long MinBalance(TableGameKind kind, TableStakes stakes) => kind switch
    {
        TableGameKind.Poker => PokerTableGame.MinBalanceFor(stakes),
        TableGameKind.Blackjack => BlackjackTableGame.MinBalanceFor(stakes),
        TableGameKind.RockPaperScissors => RpsTableGame.MinBalanceFor(stakes),
        _ => throw NoGame(kind),
    };

    /// <summary>The most a player commits to one hand at a table with these stakes.</summary>
    public static long MaxStake(TableGameKind kind, TableStakes stakes) => kind switch
    {
        TableGameKind.Poker => PokerTableGame.MaxStakeFor(stakes),
        TableGameKind.Blackjack => BlackjackTableGame.MaxStakeFor(stakes),
        TableGameKind.RockPaperScissors => RpsTableGame.MaxStakeFor(stakes),
        _ => throw NoGame(kind),
    };

    /// <summary>Starts every log line of the kind's tables.</summary>
    public static string LogPrefix(TableGameKind kind) => kind switch
    {
        TableGameKind.Poker => "WebPoker",
        TableGameKind.Blackjack => "WebBlackjackTable",
        TableGameKind.RockPaperScissors => "WebRps",
        _ => throw NoGame(kind),
    };

    /// <summary>Starts the keys of the kind's saved tables and bets in play (see <c>GameKeys</c> and <c>StakeKeys</c>); fixed by the rows already saved.</summary>
    public static string KeyPrefix(TableGameKind kind) => kind switch
    {
        TableGameKind.Poker => "poker",
        TableGameKind.Blackjack => "bjtable",
        TableGameKind.RockPaperScissors => "rps",
        _ => throw NoGame(kind),
    };

    private static ArgumentOutOfRangeException NoGame(TableGameKind kind) => new(nameof(kind), kind, "No such table game");
}
