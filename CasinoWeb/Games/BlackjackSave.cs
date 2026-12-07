using DiscordBot.Domain;

namespace CasinoWeb.Games;

/// <summary>
/// An open blackjack hand as it is saved: how it was dealt and what the player did since. <see cref="Blackjack"/> deals from a
/// given deck order and the dealer's play follows from the cards, so the same deck and the same actions give back the same hand.
/// </summary>
/// <param name="Bet">The bet the hand was dealt with; a double down in <paramref name="Actions"/> doubles it again on replay.</param>
/// <param name="Deck">The whole deck in the order it was dealt from, the cards already dealt included.</param>
/// <param name="Actions">The player's accepted actions, in order.</param>
public sealed record BlackjackSave(Guid HandId, ulong UserId, long Bet, IReadOnlyList<Card> Deck, IReadOnlyList<BlackjackPlayerAction> Actions);
