using Discord.Interactions;

namespace DiscordBot.Domain;

/// <summary>
/// The games a game leaderboard can be filtered by. Apart from the games a Discord session can create, because Slots and
/// Texas Hold'em (web only) have scores too.
/// </summary>
public enum LeaderboardGame
{
    Slots,
    Blackjack,
    [ChoiceDisplay("Texas Hold'em")]
    TexasHoldem,
    [ChoiceDisplay("Rock Paper Scissors")]
    RockPaperScissors,
    [ChoiceDisplay("Poker (five-card draw)")]
    Poker,
}

public static class LeaderboardGames
{
    /// <summary>The game names the filters match: those of the <c>game</c> detail on a <c>Game</c> transaction.</summary>
    public static readonly IReadOnlyList<string> Names = [.. Enum.GetValues<LeaderboardGame>().Select(NameOf)];

    /// <summary>The game name stored on the game's transactions.</summary>
    public static string NameOf(this LeaderboardGame game) => game switch
    {
        LeaderboardGame.Slots => "Slots",
        LeaderboardGame.Blackjack => "Blackjack",
        LeaderboardGame.TexasHoldem => "Texas Hold'em",
        LeaderboardGame.RockPaperScissors => "Rock Paper Scissors",
        LeaderboardGame.Poker => "Poker",
        _ => throw new ArgumentOutOfRangeException(nameof(game), game, null),
    };
}
