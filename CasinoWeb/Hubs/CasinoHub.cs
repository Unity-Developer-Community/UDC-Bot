using System.Security.Claims;
using CasinoWeb.Auth;
using CasinoWeb.Games;
using CasinoWeb.Tables;
using CasinoWeb.Tokens;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Services.Logging;
using DiscordBot.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace CasinoWeb.Hubs;

/// <summary>
/// The one connection a player's browser keeps open. The server decides everything; the methods take intents and return
/// results. The membership, rate limit and casino switch are applied by <see cref="CasinoHubFilter"/>.
/// </summary>
[Authorize]
public sealed class CasinoHub(
    SlotsService slots,
    SlotsWinAnnouncer announcer,
    WebBlackjackService blackjack,
    CasinoService casino,
    BotSettings settings,
    TableService tables,
    MemberDirectory members,
    TokenGiftService gifts,
    TokenHistoryService history,
    LeaderboardService leaderboards,
    ILoggingService logging) : Hub
{
    // Set when this connection was counted as present, so the disconnection is counted only for a connection that was.
    private const string PresentKey = "casino.present";
    private const int MaxNameLength = 32;

    private ulong UserId => ulong.TryParse(Context.UserIdentifier, out var id) ? id : throw new HubException(HubErrors.BadUser);

    public override async Task OnConnectedAsync()
    {
        Context.Items[PresentKey] = true;
        await tables.UserConnectedAsync(UserId);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (Context.Items.Remove(PresentKey))
            await tables.UserDisconnectedAsync(UserId);
        await base.OnDisconnectedAsync(exception);
    }

    public async Task<HubState> GetState()
    {
        // The seated table is sent even while the casino is closed, so a reload can still offer to leave it.
        var tableInfo = TablesInfo.Create(tables.AllowAiSeats, await tables.GetSeatedViewAsync(UserId));
        if (!settings.Casino.Enabled)
            return new HubState(false, 0, SlotsInfo.Create(0), new BlackjackInfo(WebBlackjackService.MinBet, null), tableInfo);

        var user = await casino.GetOrCreateCasinoUser(UserId.ToString());
        var hand = await blackjack.GetOpenHandAsync(UserId, user.Tokens);
        return new HubState(
            true,
            user.Tokens,
            SlotsInfo.Create(await slots.GetPotHundredths()),
            new BlackjackInfo(WebBlackjackService.MinBet, hand is null ? null : BlackjackHandDto.From(hand)),
            tableInfo);
    }

    [GameAction]
    public async Task<SlotsPlayDto> SlotsSpin(int bet) => Announced(await slots.SpinAsync(UserId, bet));

    /// <summary>The held reels after the flip, or <c>null</c> when the offer is gone or expired.</summary>
    [GameAction]
    public async Task<SlotsHoldDto?> SlotsToggleHold(long offerId, int reel) =>
        await slots.ToggleHoldAsync(UserId, offerId, reel) is { } hold ? SlotsHoldDto.From(hold) : null;

    [GameAction]
    public async Task<SlotsPlayDto> SlotsRespin(long offerId) => Announced(await slots.RespinAsync(UserId, offerId));

    /// <summary>Starts the announcement of a big win in Discord without waiting for it, then converts the play for the browser.</summary>
    private SlotsPlayDto Announced(SlotsPlay play)
    {
        announcer.Announce(UserId, play);
        return SlotsPlayDto.From(play);
    }

    [GameAction]
    public async Task<BlackjackPlayDto> BlackjackDeal(long bet) => BlackjackPlayDto.From(await blackjack.DealAsync(UserId, bet));

    /// <param name="action"><c>hit</c>, <c>stand</c> or <c>doubleDown</c>.</param>
    [GameAction]
    public async Task<BlackjackPlayDto> BlackjackAct(string action) => BlackjackWire.ParseAction(action) is { } parsed
        ? BlackjackPlayDto.From(await blackjack.ActAsync(UserId, parsed))
        : BlackjackPlayDto.From(new BlackjackPlay(BlackjackStatus.NotAllowed));

    /// <summary>The same claim as <c>/casino tokens daily</c>: one statement in the database decides, so a claim from Discord at the same moment pays once.</summary>
    [GameAction]
    public async Task<DailyClaimDto> ClaimDailyReward()
    {
        var reward = settings.Casino.DailyRewardTokens;
        var (success, awarded, balance, nextRewardTime) = await casino.TryClaimDailyReward(UserId.ToString());
        return success
            ? new DailyClaimDto("ok", awarded, balance, new DailyInfo(reward, settings.Casino.DailyRewardIntervalSeconds))
            : new DailyClaimDto("notYet", 0, balance, DailyInfo.Create(reward, nextRewardTime));
    }

    #region Tokens

    /// <summary>Up to 10 members whose name contains <paramref name="text"/> (2 to 32 characters, else none): the possible recipients of a gift.</summary>
    [GameAction]
    public async Task<IReadOnlyList<MemberDto>> MembersSearch(string text) => [.. (await members.SearchAsync(UserId, text)).Select(MemberDto.From)];

    /// <summary>The same transfer as <c>/casino tokens gift</c>. The recipient's open pages get the new balance and a notice.</summary>
    /// <param name="recipientId">A member the search lists, as text: Discord IDs exceed JavaScript's safe integers.</param>
    [GameAction]
    public async Task<GiftResultDto> GiftTokens(string recipientId, long amount)
    {
        var result = await gifts.GiftAsync(UserId, DisplayName, recipientId, amount);
        if (result is { Status: GiftStatus.Ok, RecipientBalance: { } recipientBalance })
        {
            // The tokens have moved: a failed push must not make the sender retry a gift already made.
            try
            {
                await Clients.User(result.RecipientId).SendAsync("BalanceChanged", new BalanceChangedDto(recipientBalance, new GiftNoticeDto(result.SenderName, amount)));
            }
            catch (Exception e)
            {
                await logging.LogChannelAndFile($"CasinoHub: ERROR notifying {result.RecipientId} of a gift: {e.Message}", ExtendedLogSeverity.Error);
            }
        }
        return GiftResultDto.From(result);
    }

    /// <summary>The member's transactions, newest first, 20 at a time.</summary>
    /// <param name="beforeId">The ID of the last row already shown, or <c>null</c> for the newest page.</param>
    [GameAction]
    public async Task<HistoryPageDto> History(int? beforeId) => HistoryPageDto.From(await history.GetPageAsync(UserId, beforeId));

    /// <summary>The member's results per game, the most played first: the numbers of <c>/casino statistics</c>.</summary>
    [GameAction]
    public async Task<IReadOnlyList<GameStatisticDto>> Statistics() =>
        [.. (await casino.GetGameStatistics(UserId.ToString())).Select(GameStatisticDto.From)];

    /// <summary>The 15 richest members, and the member's own row when outside them: the ranking of <c>/casino tokens leaderboard</c>.</summary>
    [GameAction]
    public async Task<TokenLeaderboardDto> TokenLeaderboard() => TokenLeaderboardDto.From(await leaderboards.GetTokenLeaderboardAsync(UserId));

    /// <summary>The 9 best scores, and the member's own row when outside them: the ranking of <c>/casino leaderboard</c>.</summary>
    /// <param name="game"><c>null</c> for every game, else one of <c>Slots</c>, <c>Blackjack</c>, <c>Texas Hold'em</c>, <c>Rock Paper Scissors</c> or <c>Poker</c>; any other text is refused.</param>
    [GameAction]
    public async Task<GameLeaderboardDto> GameLeaderboard(string? game) =>
        LeaderboardService.IsKnownFilter(game)
            ? GameLeaderboardDto.From(await leaderboards.GetGameLeaderboardAsync(UserId, game))
            : throw new HubException(HubErrors.UnknownGame);

    #endregion

    #region Tables

    [GameAction]
    public IReadOnlyList<TableSummaryDto> TablesList() => [.. tables.List().Select(TableSummaryDto.From)];

    /// <param name="kind">The game: <c>poker</c>, <c>blackjack</c> or <c>rockPaperScissors</c>.</param>
    /// <param name="stake">The big blind (poker) or bet of one of the presets of the game in <see cref="TablesInfo.Kinds"/>.</param>
    [GameAction]
    public async Task<TableCallDto> TableCreate(string kind, long stake) =>
        TableCallDto.From(TableWire.TryParse<TableGameKind>(kind, out var game)
            ? await tables.CreateAsync(UserId, DisplayName, game, stake)
            : new TableResult(TableStatus.BadStakes));

    /// <summary>Follows a table with public information only; the answer and the pushes show no hole cards but the showdown's.</summary>
    public async Task<TableCallDto> TableWatch(int tableId) => TableCallDto.From(await tables.WatchAsync(UserId, tableId));

    public Task TableUnwatch() => tables.UnwatchAsync(UserId);

    /// <param name="seat">The seat wanted, or <c>null</c> for the first free one.</param>
    [GameAction]
    public async Task<TableCallDto> TableSit(int tableId, int? seat) => TableCallDto.From(await tables.SitAsync(UserId, DisplayName, tableId, seat));

    /// <summary>Allowed while the casino is closed: a hand the player is in folds for them.</summary>
    public async Task<TableCallDto> TableLeave() => TableCallDto.From(await tables.LeaveAsync(UserId));

    [GameAction]
    public async Task<TableCallDto> TableAddAi() => TableCallDto.From(await tables.AddAiAsync(UserId));

    [GameAction]
    public async Task<TableCallDto> TableRemoveAi() => TableCallDto.From(await tables.RemoveAiAsync(UserId));

    /// <param name="action"><c>fold</c>, <c>check</c>, <c>call</c>, <c>bet</c>, <c>raise</c> or <c>allIn</c>.</param>
    /// <param name="amount">For a bet or raise, the total of the player's bet in this street.</param>
    [GameAction]
    public async Task<TableCallDto> PokerAct(string action, long amount) => TableCallDto.From(await tables.ActAsync(UserId, action, amount));

    /// <param name="action"><c>hit</c>, <c>stand</c> or <c>doubleDown</c>; a double down takes a second bet first and is refused when the balance cannot cover it.</param>
    [GameAction]
    public async Task<TableCallDto> BlackjackTableAct(string action) =>
        TableCallDto.From(await tables.ActAsync(UserId, action, game: TableGameKind.Blackjack));

    /// <param name="choice"><c>rock</c>, <c>paper</c> or <c>scissors</c>; a choice stays secret until both players have chosen.</param>
    [GameAction]
    public async Task<TableCallDto> RpsChoose(string choice) =>
        TableCallDto.From(await tables.ActAsync(UserId, choice, game: TableGameKind.RockPaperScissors));

    private string DisplayName
    {
        get
        {
            var name = Context.User?.FindFirstValue(AuthenticationSetup.DisplayNameClaim)?.Trim();
            return string.IsNullOrEmpty(name) ? UserId.ToString() : name.Length > MaxNameLength ? name[..MaxNameLength] : name;
        }
    }

    #endregion
}
