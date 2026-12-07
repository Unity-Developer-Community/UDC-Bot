using System.Globalization;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Services.Logging;

namespace CasinoWeb.Tokens;

public enum GiftStatus
{
    Ok,
    InvalidAmount,
    InsufficientTokens,
    Self,
    UnknownRecipient,
    Failed,
}

/// <summary>What a gift did. For <see cref="GiftStatus.Ok"/> the balances are the two accounts' after it, or <c>null</c> when reading one failed.</summary>
public sealed record GiftResult(GiftStatus Status, string RecipientId = "", string RecipientName = "", string SenderName = "", long? SenderBalance = null, long? RecipientBalance = null);

/// <summary>
/// Gifts tokens from the logged-in member to another: the same <see cref="CasinoService.TransferTokens"/> as
/// <c>/casino tokens gift</c> (the same <c>Gift</c> rows on both sides), after the checks the Discord command makes. The
/// recipient must be one <see cref="MemberDirectory.SearchAsync"/> can list: a casino account with a name.
/// </summary>
public sealed class TokenGiftService(CasinoService casino, MemberDirectory members, ILoggingService logging)
{
    private const string ServiceName = "TokenGiftService";

    /// <param name="recipientId">The recipient's Discord ID as text: it exceeds JavaScript's safe integers.</param>
    /// <param name="senderFallbackName">The sender's name for the log and the recipient's notice when the bot has not named them.</param>
    public async Task<GiftResult> GiftAsync(ulong senderId, string senderFallbackName, string recipientId, long amount)
    {
        if (amount <= 0)
            return new GiftResult(GiftStatus.InvalidAmount);
        if (!ulong.TryParse(recipientId, NumberStyles.None, CultureInfo.InvariantCulture, out var recipient))
            return new GiftResult(GiftStatus.UnknownRecipient);
        if (recipient == senderId)
            return new GiftResult(GiftStatus.Self);

        var sender = senderId.ToString(CultureInfo.InvariantCulture);
        var receiver = recipient.ToString(CultureInfo.InvariantCulture);
        var names = await members.NamesAsync([sender, receiver]);
        if (!names.TryGetValue(receiver, out var recipientName))
            return new GiftResult(GiftStatus.UnknownRecipient);
        var senderName = names.GetValueOrDefault(sender) ?? senderFallbackName;

        bool moved;
        try
        {
            moved = await casino.TransferTokens(sender, receiver, amount);
        }
        catch (Exception e)
        {
            await logging.LogChannelAndFile($"{ServiceName}: ERROR gifting {amount} tokens from {sender} to {receiver}: {e.Message}", ExtendedLogSeverity.Error);
            return new GiftResult(GiftStatus.Failed);
        }

        if (!moved)
            return new GiftResult(GiftStatus.InsufficientTokens);

        // The tokens have moved: what follows must not turn the gift into a failure the member would retry.
        var senderBalance = await ReadBalanceAsync(sender);
        var recipientBalance = await ReadBalanceAsync(receiver);
        await LogAfterTransferAsync($"Token Gift: {senderName} gifted {amount} tokens to {recipientName}", ExtendedLogSeverity.Info);
        return new GiftResult(GiftStatus.Ok, receiver, recipientName, senderName, senderBalance, recipientBalance);
    }

    private async Task<long?> ReadBalanceAsync(string userId)
    {
        try
        {
            return (await casino.GetOrCreateCasinoUser(userId)).Tokens;
        }
        catch (Exception e)
        {
            await LogAfterTransferAsync($"{ServiceName}: ERROR reading the balance of {userId} after a gift: {e.Message}", ExtendedLogSeverity.Error);
            return null;
        }
    }

    private async Task LogAfterTransferAsync(string message, ExtendedLogSeverity severity)
    {
        try
        {
            await logging.LogChannelAndFile(message, severity);
        }
        catch (Exception)
        {
            // The log channel or file is down too: there is nowhere left to report it.
        }
    }
}
