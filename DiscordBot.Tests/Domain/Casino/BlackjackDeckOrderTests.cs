using DiscordBot.Domain;

namespace DiscordBot.Tests.Domain.Casino;

/// <summary>The deck-order seam of <see cref="Blackjack"/>: a game given a deck deals from it, one without keeps shuffling (AC14).</summary>
public class BlackjackDeckOrderTests
{
    private const ulong UserId = 42;

    private static Card[] Cards(params int[] values) => [.. values.Select(v => new Card(v, CardSuit.Spades))];

    private static (Blackjack Game, GameSession<Blackjack> Session) Start(Blackjack game)
    {
        var session = new GameSession<Blackjack>(game, maxSeats: 1);
        Assert.True(session.AddPlayer(UserId, 10));
        session.SetPlayerReady(UserId, true);
        return (game, session);
    }

    [Fact]
    public void ADeckOrder_IsDealtPlayerDealerPlayerDealer_ThenDrawnInOrder()
    {
        var (game, session) = Start(new Blackjack(Cards(2, 10, 3, 7, 4, 6)));
        var player = session.GetPlayer(UserId)!;

        Assert.Equal([2, 3], game.GameData[player].PlayerCards.Select(c => c.Value));
        Assert.Equal([10, 7], game.DealerCards.Select(c => c.Value));
        session.DoPlayerAction(UserId, BlackjackPlayerAction.Hit);
        Assert.Equal([2, 3, 4], game.GameData[player].PlayerCards.Select(c => c.Value));
    }

    [Fact]
    public void TheDealtDeck_IsTheWholeOrderBeforeAnyCardWasDrawn()
    {
        var (game, session) = Start(new Blackjack(Cards(2, 10, 3, 7, 4, 6)));
        session.DoPlayerAction(UserId, BlackjackPlayerAction.Hit);

        Assert.Equal([2, 10, 3, 7, 4, 6], game.DealtDeck.Select(c => c.Value));
    }

    [Fact]
    public void ReplayingTheDealtDeckAndTheActions_GivesTheSameHand()
    {
        var (first, firstSession) = Start(new Blackjack());
        var firstPlayer = firstSession.GetPlayer(UserId)!;
        if (first.CanPlayerAct(firstPlayer))
            firstSession.DoPlayerAction(UserId, BlackjackPlayerAction.Hit);

        var (again, againSession) = Start(new Blackjack(first.DealtDeck));
        var againPlayer = againSession.GetPlayer(UserId)!;
        foreach (var action in first.GameData[firstPlayer].Actions)
            againSession.DoPlayerAction(UserId, action);

        Assert.Equal(first.GameData[firstPlayer].PlayerCards.Select(c => (c.Value, c.Suit)), again.GameData[againPlayer].PlayerCards.Select(c => (c.Value, c.Suit)));
        Assert.Equal(first.DealerCards.Select(c => (c.Value, c.Suit)), again.DealerCards.Select(c => (c.Value, c.Suit)));
    }

    [Fact]
    public void WithoutADeckOrder_TheGameShufflesAFullDeck()
    {
        var (game, _) = Start(new Blackjack());

        Assert.Equal(52, game.DealtDeck.Count);
        Assert.Equal(52, game.DealtDeck.Select(c => (c.Value, c.Suit)).Distinct().Count());
    }

    [Fact]
    public void TheDealtDeck_IsEmptyBeforeTheGameStarts()
    {
        Assert.Empty(new Blackjack().DealtDeck);
    }
}
