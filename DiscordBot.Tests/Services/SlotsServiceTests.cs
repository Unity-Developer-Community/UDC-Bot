using Discord;
using DiscordBot.Domain;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Services.Logging;
using DiscordBot.Settings;

namespace DiscordBot.Tests.Services;

public class SlotsServiceTests
{
    private const ulong UserId = 42;
    private static readonly long Floor = SlotSettlementMath.JackpotFloorHundredths;

    #region Test doubles

    private sealed class FakeLedger : ISlotsLedger
    {
        public long Tokens { get; set; } = 1_000;
        public long Pot { get; set; } = Floor;
        public List<(long Delta, Dictionary<string, string> Details)> Credits { get; } = [];
        /// <summary>The bets given back by <see cref="Release"/>.</summary>
        public List<long> Releases { get; } = [];
        public bool FailCredit { get; set; }
        public bool FailRelease { get; set; }
        public bool ClaimReturnsNothing { get; set; }
        public Func<Task>? BeforeGetTokens { get; set; }

        /// <summary>Runs right before a settlement, to see what the service did before it paid.</summary>
        public Action? BeforeSettle { get; set; }

        /// <summary>Runs right before a bet is reserved, to change the balance the way a concurrent command would.</summary>
        public Action? BeforeReserve { get; set; }

        public async Task<long> GetTokens(string userId)
        {
            if (BeforeGetTokens is not null) await BeforeGetTokens();
            return Tokens;
        }

        public Task<bool> Reserve(string userId, long bet)
        {
            BeforeReserve?.Invoke();
            if (Tokens < bet) return Task.FromResult(false);
            Tokens -= bet;
            return Task.FromResult(true);
        }

        public Task Release(string userId, long bet)
        {
            if (FailRelease) throw new InvalidOperationException("database down");
            Tokens += bet;
            Releases.Add(bet);
            return Task.CompletedTask;
        }

        /// <summary>Credits are recorded with the net amount, like the transaction row.</summary>
        public Task<long> Settle(string userId, long payout, long net, Dictionary<string, string> details)
        {
            BeforeSettle?.Invoke();
            if (FailCredit) throw new InvalidOperationException("database down");
            Tokens += payout;
            Credits.Add((net, details));
            return Task.FromResult(Tokens);
        }

        public Task<long> GetPot() => Task.FromResult(Pot);

        public Task<long> AddContribution(long hundredths) => Task.FromResult(Pot += hundredths);

        public Task<long> ClaimShare(int bet)
        {
            if (ClaimReturnsNothing) return Task.FromResult(0L);
            var share = SlotSettlementMath.JackpotShare(Pot, bet);
            Pot = SlotSettlementMath.PotAfterClaim(Pot, share);
            return Task.FromResult(share);
        }
    }

    /// <summary>Hands out the scripted values in order, so a test chooses the stops and the hold roll.</summary>
    private sealed class ScriptedRandom : ISlotRandom
    {
        private readonly Queue<int> _values = new();

        public void Enqueue(params int[] values)
        {
            foreach (var value in values) _values.Enqueue(value);
        }

        public int Next(int maxExclusive)
        {
            var value = _values.Dequeue();
            Assert.InRange(value, 0, maxExclusive - 1);
            return value;
        }
    }

    private sealed class StubRenderer(bool fail = false) : SlotsRenderer(new BotSettings { AssetsRootPath = "unused" })
    {
        public override Task<MemoryStream> RenderSpinAsync(SlotResult result) =>
            fail ? throw new InvalidOperationException("no art") : Task.FromResult(new MemoryStream([1, 2, 3]));
    }

    /// <summary>Keeps what the service saves and deletes, in order.</summary>
    private sealed class RecordingHoldStore : ISlotsHoldStore
    {
        public List<string> Events { get; } = [];
        public Dictionary<ulong, SlotsHoldOffer> Offers { get; } = [];
        public bool FailSave { get; set; }
        public bool FailDelete { get; set; }

        /// <summary>While set, a save waits for it, as a slow database does.</summary>
        public Task? BlockSave { get; set; }

        public async Task SaveAsync(ulong userId, SlotsHoldOffer offer)
        {
            if (BlockSave is not null) await BlockSave;
            if (FailSave) throw new InvalidOperationException("store down");
            Events.Add($"save {offer.OfferId} [{string.Join(',', offer.Held.Select(h => h ? 1 : 0))}]");
            Offers[userId] = offer;
        }

        public Task DeleteAsync(ulong userId)
        {
            if (FailDelete) throw new InvalidOperationException("store down");
            Events.Add("delete");
            Offers.Remove(userId);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeLogging : ILoggingService
    {
        public List<string> Messages { get; } = [];
        public void LogXp(string channel, string user, float baseXp, float bonusXp, float xpReduce, int totalXp) { }

        public Task Log(LogBehaviour behaviour, string message, ExtendedLogSeverity severity = ExtendedLogSeverity.Info, Embed? embed = null)
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }

        public Task<IUserMessage?> LogComponentsToChannel(MessageComponent components, IReadOnlyCollection<FileAttachment>? files = null, LogTopic topic = LogTopic.General) => Task.FromResult<IUserMessage?>(null);
    }

    private sealed class Fixture
    {
        public FakeLedger Ledger { get; } = new();
        public ScriptedRandom Random { get; } = new();
        public FakeTime Time { get; } = new();
        public FakeLogging Logging { get; } = new();
        public SlotsService Service { get; }

        public Fixture(bool renderFails = false, bool noRenderer = false, ISlotsHoldStore? holdStore = null)
        {
            Service = new SlotsService(Ledger, Random, noRenderer ? null : new StubRenderer(renderFails), Logging, Time, holdStore);
        }

        /// <summary>Queues the stops that put these symbols on the payline.</summary>
        public void Stops(params SlotSymbol[] line)
        {
            Random.Enqueue(line.Select((symbol, reel) => SlotMachine.Reels[reel].ToList().IndexOf(symbol)).ToArray());
        }

        /// <summary>A losing spin whose hold roll offers a hold (rolls below the offer chance).</summary>
        public void LosingSpinWithHold()
        {
            Stops(SlotSymbol.Lemon, SlotSymbol.Bell, SlotSymbol.Grape);
            Random.Enqueue(0);
        }

        public void LosingSpinWithoutHold()
        {
            Stops(SlotSymbol.Lemon, SlotSymbol.Bell, SlotSymbol.Grape);
            Random.Enqueue(99);
        }
    }

    private static int StopOf(int reel, SlotSymbol symbol) => SlotMachine.Reels[reel].ToList().IndexOf(symbol);

    #endregion

    #region Settlement (AC2, AC6, AC7)

    [Fact]
    public async Task Spin_Loss_ChargesTheBetAndFeedsTheJackpot()
    {
        var f = new Fixture();
        f.LosingSpinWithoutHold();

        var play = await f.Service.SpinAsync(UserId, 10);

        Assert.Equal(SlotsStatus.Ok, play.Status);
        Assert.Equal(-10, play.Net);
        Assert.Equal(990, play.Balance);
        Assert.Equal(990, f.Ledger.Tokens);
        var credit = Assert.Single(f.Ledger.Credits);
        Assert.Equal(-10, credit.Delta);
        Assert.Equal("Slots", credit.Details["game"]);
        Assert.Equal(Floor + 50, f.Ledger.Pot);
        Assert.Equal(f.Ledger.Pot, play.PotHundredths);
    }

    [Fact]
    public async Task Spin_SmallBet_StillFeedsTheJackpot()
    {
        var f = new Fixture();
        f.LosingSpinWithoutHold();

        await f.Service.SpinAsync(UserId, 1);

        Assert.Equal(Floor + 5, f.Ledger.Pot);
    }

    [Fact]
    public async Task Spin_Win_PaysMultiplierTimesBet()
    {
        var f = new Fixture();
        f.Stops(SlotSymbol.Seven, SlotSymbol.Seven, SlotSymbol.Seven);

        var play = await f.Service.SpinAsync(UserId, 5);

        Assert.Equal(500, play.Payout);
        Assert.Equal(495, play.Net);
        Assert.Equal(1_495, f.Ledger.Tokens);
        Assert.Equal(495, Assert.Single(f.Ledger.Credits).Delta);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(50)]
    [InlineData(1)]
    public async Task Spin_Jackpot_PaysBetOverHundredOfThePotAndKeepsTheRest(int bet)
    {
        var f = new Fixture();
        f.Ledger.Pot = 250_000;
        f.Stops(SlotSymbol.Diamond, SlotSymbol.Diamond, SlotSymbol.Diamond);

        var play = await f.Service.SpinAsync(UserId, bet);

        var potWithBet = 250_000 + SlotSettlementMath.Contribution(bet);
        var share = SlotSettlementMath.JackpotShare(potWithBet, bet);
        Assert.True(play.Result!.IsJackpot);
        Assert.Equal(share / 100, play.Payout);
        Assert.Equal(share / 100 - bet, play.Net);
        Assert.Equal(Math.Max(potWithBet - share, Floor), f.Ledger.Pot);
        Assert.Equal(share / 100, long.Parse(Assert.Single(f.Ledger.Credits).Details["jackpot"]));
    }

    [Fact]
    public async Task Spin_Jackpot_TopsThePotUpToTheFloor()
    {
        var f = new Fixture();
        f.Ledger.Pot = Floor;
        f.Stops(SlotSymbol.Diamond, SlotSymbol.Diamond, SlotSymbol.Diamond);

        await f.Service.SpinAsync(UserId, 100);

        Assert.Equal(Floor, f.Ledger.Pot);
    }

    [Fact]
    public async Task Spin_JackpotSettlementFails_LogsTheClaimedAmount()
    {
        var f = new Fixture();
        f.Ledger.FailCredit = true;
        f.Stops(SlotSymbol.Diamond, SlotSymbol.Diamond, SlotSymbol.Diamond);

        var play = await f.Service.SpinAsync(UserId, 100);

        Assert.Equal(SlotsStatus.Failed, play.Status);
        Assert.Contains(f.Logging.Messages, m => m.Contains("claimed") && m.Contains($"{Floor / 100 + 5}") && m.Contains(UserId.ToString()));
    }

    [Fact]
    public async Task Spin_CreditFails_LogsWhatThePlayerIsOwed()
    {
        var f = new Fixture();
        f.Ledger.FailCredit = true;
        f.Stops(SlotSymbol.Star, SlotSymbol.Star, SlotSymbol.Star);

        var play = await f.Service.SpinAsync(UserId, 10);

        Assert.Equal(SlotsStatus.Failed, play.Status);
        Assert.Contains(f.Logging.Messages, m => m.Contains(UserId.ToString()) && m.Contains("200 tokens for a spin") && m.Contains("bet 10"));
        // The bet stays taken, which is why the log owes the whole payout.
        Assert.Equal(990, f.Ledger.Tokens);
        Assert.Empty(f.Ledger.Releases);
    }

    [Fact]
    public async Task Spin_JackpotRowMissing_RefusesBeforeAnythingChanges()
    {
        var f = new Fixture();
        f.Ledger.Pot = 0;
        f.Stops(SlotSymbol.Diamond, SlotSymbol.Diamond, SlotSymbol.Diamond);

        var play = await f.Service.SpinAsync(UserId, 10);

        Assert.Equal(SlotsStatus.Failed, play.Status);
        Assert.Equal(1_000, f.Ledger.Tokens);
        Assert.Empty(f.Ledger.Credits);
        Assert.Equal(0, f.Ledger.Pot);
        Assert.Contains(f.Logging.Messages, m => m.Contains("jackpot"));
    }

    [Fact]
    public async Task Spin_JackpotClaimReturnsNothing_DoesNotChargeTheBet()
    {
        var f = new Fixture();
        f.Ledger.ClaimReturnsNothing = true;
        f.Stops(SlotSymbol.Diamond, SlotSymbol.Diamond, SlotSymbol.Diamond);

        var play = await f.Service.SpinAsync(UserId, 10);

        Assert.Equal(SlotsStatus.Failed, play.Status);
        Assert.Equal(1_000, f.Ledger.Tokens);
        Assert.Equal([10L], f.Ledger.Releases);
        Assert.Empty(f.Ledger.Credits);
        Assert.Contains(f.Logging.Messages, m => m.Contains("returned 0"));
    }

    [Fact]
    public async Task Spin_LosingSpinSettlementFails_GivesTheBetBack()
    {
        var f = new Fixture();
        f.Ledger.FailCredit = true;
        f.LosingSpinWithoutHold();

        var play = await f.Service.SpinAsync(UserId, 10);

        Assert.Equal(SlotsStatus.Failed, play.Status);
        Assert.Equal(1_000, f.Ledger.Tokens);
        Assert.Equal([10L], f.Ledger.Releases);
    }

    [Fact]
    public async Task Spin_FailsAfterTheBetWasTaken_AndTheRefundFails_LogsTheBetThePlayerIsOwed()
    {
        var f = new Fixture();
        f.Ledger.ClaimReturnsNothing = true;
        f.Ledger.FailRelease = true;
        f.Stops(SlotSymbol.Diamond, SlotSymbol.Diamond, SlotSymbol.Diamond);

        var play = await f.Service.SpinAsync(UserId, 10);

        Assert.Equal(SlotsStatus.Failed, play.Status);
        Assert.Contains(f.Logging.Messages, m => m.Contains(UserId.ToString()) && m.Contains("bet of 10 tokens could not be given back"));
    }

    [Fact]
    public async Task Spin_BalanceSpentAfterTheCheck_IsRefusedAndChangesNothing()
    {
        var f = new Fixture();
        // A gift or a table game spends the tokens between the balance check and the reservation.
        f.Ledger.BeforeReserve = () => f.Ledger.Tokens = 5;
        f.LosingSpinWithoutHold();

        var play = await f.Service.SpinAsync(UserId, 10);

        Assert.Equal(SlotsStatus.InsufficientTokens, play.Status);
        Assert.Equal(5, f.Ledger.Tokens);
        AssertUntouched(f);
    }

    #endregion

    #region Refusals (AC3)

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(101)]
    public async Task Spin_BetOutsideLimits_ChangesNothing(int bet)
    {
        var f = new Fixture();

        var play = await f.Service.SpinAsync(UserId, bet);

        Assert.Equal(SlotsStatus.InvalidBet, play.Status);
        AssertUntouched(f);
    }

    [Fact]
    public async Task Spin_BalanceBelowTheBet_ChangesNothing()
    {
        var f = new Fixture();
        f.Ledger.Tokens = 9;

        var play = await f.Service.SpinAsync(UserId, 10);

        Assert.Equal(SlotsStatus.InsufficientTokens, play.Status);
        Assert.Equal(9, f.Ledger.Tokens);
        AssertUntouched(f);
    }

    private static void AssertUntouched(Fixture f)
    {
        Assert.Empty(f.Ledger.Credits);
        Assert.Equal(Floor, f.Ledger.Pot);
    }

    #endregion

    #region Per-user guard (AC4)

    [Fact]
    public async Task Spin_WhilePreviousSpinIsProcessing_IsRefusedAndChangesNothing()
    {
        var f = new Fixture();
        f.LosingSpinWithoutHold();
        var release = new TaskCompletionSource();
        f.Ledger.BeforeGetTokens = () => release.Task;

        var first = f.Service.SpinAsync(UserId, 10);
        var second = await f.Service.SpinAsync(UserId, 10);
        release.SetResult();
        var firstPlay = await first;

        Assert.Equal(SlotsStatus.Busy, second.Status);
        Assert.Equal(SlotsStatus.Ok, firstPlay.Status);
        Assert.Single(f.Ledger.Credits);
        Assert.Equal(990, f.Ledger.Tokens);
    }

    [Fact]
    public async Task Spin_AfterAFailure_IsAllowedAgain()
    {
        var f = new Fixture();
        f.Ledger.FailCredit = true;
        f.LosingSpinWithoutHold();
        Assert.Equal(SlotsStatus.Failed, (await f.Service.SpinAsync(UserId, 10)).Status);

        f.Ledger.FailCredit = false;
        f.LosingSpinWithoutHold();
        Assert.Equal(SlotsStatus.Ok, (await f.Service.SpinAsync(UserId, 10)).Status);
    }

    [Fact]
    public async Task Spin_DifferentUsers_DoNotBlockEachOther()
    {
        var f = new Fixture();
        f.LosingSpinWithoutHold();
        f.LosingSpinWithoutHold();
        var release = new TaskCompletionSource();
        var gated = false;
        // Only the first player's balance read waits, so the two spins never touch the scripted randomness at the same time.
        f.Ledger.BeforeGetTokens = () =>
        {
            if (gated) return Task.CompletedTask;
            gated = true;
            return release.Task;
        };

        var first = f.Service.SpinAsync(UserId, 10);
        var second = await f.Service.SpinAsync(UserId + 1, 10);
        release.SetResult();

        Assert.Equal(SlotsStatus.Ok, second.Status);
        Assert.Equal(SlotsStatus.Ok, (await first).Status);
    }

    #endregion

    #region Hold and respin (AC9)

    [Fact]
    public async Task Hold_IsOfferedOnALosingSpin_WithNothingHeld()
    {
        var f = new Fixture();
        f.LosingSpinWithHold();

        var play = await f.Service.SpinAsync(UserId, 10);

        Assert.NotNull(play.Hold);
        Assert.Equal(10, play.Hold!.Bet);
        Assert.All(play.Hold.Held, held => Assert.False(held));
    }

    [Fact]
    public async Task Respin_KeepsHeldReelsPaysAtTheOriginalBetAndCostsNothing()
    {
        var f = new Fixture();
        f.LosingSpinWithHold();
        var spin = await f.Service.SpinAsync(UserId, 10);
        var hold = (await f.Service.ToggleHoldAsync(UserId, spin.Hold!.OfferId, 0))!;
        Assert.True(hold.Held[0]);
        // Reel 0 stays on the lemon; the other two land on lemons: three lemons pay 3x.
        f.Random.Enqueue(StopOf(1, SlotSymbol.Lemon), StopOf(2, SlotSymbol.Lemon));
        var potBefore = f.Ledger.Pot;

        var respin = await f.Service.RespinAsync(UserId, hold.OfferId);

        Assert.Equal(SlotsStatus.Ok, respin.Status);
        Assert.True(respin.Result!.IsRespin);
        Assert.Equal(spin.Result!.Stops[0], respin.Result.Stops[0]);
        Assert.Equal(30, respin.Payout);
        Assert.Equal(30, respin.Net);
        Assert.Null(respin.Hold);
        Assert.Equal(potBefore, f.Ledger.Pot);
        var credit = f.Ledger.Credits[^1];
        Assert.Equal(30, credit.Delta);
        Assert.Equal("Slots", credit.Details["game"]);
        Assert.Equal(1_020, f.Ledger.Tokens);
    }

    [Fact]
    public async Task Respin_CannotBeUsedTwiceOnTheSameOffer()
    {
        var f = new Fixture();
        f.LosingSpinWithHold();
        var spin = await f.Service.SpinAsync(UserId, 10);
        f.Random.Enqueue(0, 0, 0);
        Assert.Equal(SlotsStatus.Ok, (await f.Service.RespinAsync(UserId, spin.Hold!.OfferId)).Status);
        var creditsAfterFirst = f.Ledger.Credits.Count;
        var balanceAfterFirst = f.Ledger.Tokens;

        var second = await f.Service.RespinAsync(UserId, spin.Hold.OfferId);

        Assert.Equal(SlotsStatus.NoHold, second.Status);
        Assert.Equal(creditsAfterFirst, f.Ledger.Credits.Count);
        Assert.Equal(balanceAfterFirst, f.Ledger.Tokens);
    }

    [Fact]
    public async Task Respin_ThatWinsNothing_RecordsNoTransaction()
    {
        var f = new Fixture();
        f.LosingSpinWithHold();
        var spin = await f.Service.SpinAsync(UserId, 10);
        var creditsBefore = f.Ledger.Credits.Count;
        f.Random.Enqueue(StopOf(0, SlotSymbol.Lemon), StopOf(1, SlotSymbol.Bell), StopOf(2, SlotSymbol.Grape));

        var respin = await f.Service.RespinAsync(UserId, spin.Hold!.OfferId);

        Assert.Equal(SlotsStatus.Ok, respin.Status);
        Assert.Equal(0, respin.Net);
        Assert.Equal(creditsBefore, f.Ledger.Credits.Count);
        Assert.Equal(990, respin.Balance);
    }

    [Fact]
    public async Task Respin_JackpotRowMissing_KeepsTheOffer()
    {
        var f = new Fixture();
        f.LosingSpinWithHold();
        var spin = await f.Service.SpinAsync(UserId, 10);
        f.Ledger.Pot = 0;

        var failed = await f.Service.RespinAsync(UserId, spin.Hold!.OfferId);
        f.Ledger.Pot = Floor;
        f.Random.Enqueue(StopOf(0, SlotSymbol.Lemon), StopOf(1, SlotSymbol.Bell), StopOf(2, SlotSymbol.Grape));
        var retry = await f.Service.RespinAsync(UserId, spin.Hold!.OfferId);

        Assert.Equal(SlotsStatus.Failed, failed.Status);
        Assert.Equal(SlotsStatus.Ok, retry.Status);
    }

    [Fact]
    public async Task Respin_CreditFails_LogsWhatThePlayerIsOwed()
    {
        var f = new Fixture();
        f.LosingSpinWithHold();
        var spin = await f.Service.SpinAsync(UserId, 10);
        f.Ledger.FailCredit = true;
        f.Random.Enqueue(StopOf(0, SlotSymbol.Grape), StopOf(1, SlotSymbol.Bell), StopOf(2, SlotSymbol.Grape));

        var respin = await f.Service.RespinAsync(UserId, spin.Hold!.OfferId);

        Assert.Equal(SlotsStatus.Failed, respin.Status);
        Assert.Contains(f.Logging.Messages, m => m.Contains(UserId.ToString()) && m.Contains("20 tokens for a free respin") && m.Contains("payout 20, bet 10"));
    }

    [Fact]
    public async Task Respin_OfAnOfferThatNeverExisted_IsRefused()
    {
        var f = new Fixture();

        Assert.Equal(SlotsStatus.NoHold, (await f.Service.RespinAsync(UserId, 999)).Status);
    }

    [Fact]
    public async Task Hold_ExpiresAfterTenMinutes()
    {
        var f = new Fixture();
        f.LosingSpinWithHold();
        var spin = await f.Service.SpinAsync(UserId, 10);

        f.Time.Now += TimeSpan.FromMinutes(9);
        Assert.NotNull(await f.Service.ToggleHoldAsync(UserId, spin.Hold!.OfferId, 1));

        f.Time.Now += TimeSpan.FromMinutes(1);
        Assert.Null(await f.Service.ToggleHoldAsync(UserId, spin.Hold.OfferId, 1));
        Assert.Equal(SlotsStatus.NoHold, (await f.Service.RespinAsync(UserId, spin.Hold.OfferId)).Status);
    }

    [Fact]
    public async Task Hold_EndsAtThePlayersNextSpin()
    {
        var f = new Fixture();
        f.LosingSpinWithHold();
        var spin = await f.Service.SpinAsync(UserId, 10);
        f.LosingSpinWithoutHold();
        await f.Service.SpinAsync(UserId, 10);

        Assert.Null(await f.Service.ToggleHoldAsync(UserId, spin.Hold!.OfferId, 0));
        Assert.Equal(SlotsStatus.NoHold, (await f.Service.RespinAsync(UserId, spin.Hold.OfferId)).Status);
    }

    [Fact]
    public async Task Hold_BelongsToThePlayerWhoGotIt()
    {
        var f = new Fixture();
        f.LosingSpinWithHold();
        var spin = await f.Service.SpinAsync(UserId, 10);

        Assert.Null(await f.Service.ToggleHoldAsync(UserId + 1, spin.Hold!.OfferId, 0));
        Assert.Equal(SlotsStatus.NoHold, (await f.Service.RespinAsync(UserId + 1, spin.Hold.OfferId)).Status);
    }

    [Fact]
    public async Task Hold_ToggleFlipsTheReelBackAndForth()
    {
        var f = new Fixture();
        f.LosingSpinWithHold();
        var spin = await f.Service.SpinAsync(UserId, 10);

        Assert.True((await f.Service.ToggleHoldAsync(UserId, spin.Hold!.OfferId, 2))!.Held[2]);
        Assert.False((await f.Service.ToggleHoldAsync(UserId, spin.Hold.OfferId, 2))!.Held[2]);
        Assert.Null(await f.Service.ToggleHoldAsync(UserId, spin.Hold.OfferId, 3));
    }

    #endregion

    #region Hold store seam (AC10, AC14)

    [Fact]
    public async Task HoldStore_ReceivesEachOfferAndEachToggle_WithItsExpiry()
    {
        var store = new RecordingHoldStore();
        var f = new Fixture(holdStore: store);
        f.LosingSpinWithHold();

        var spin = await f.Service.SpinAsync(UserId, 10);
        await f.Service.ToggleHoldAsync(UserId, spin.Hold!.OfferId, 1);

        Assert.Equal(["save 1 [0,0,0]", "save 1 [0,1,0]"], store.Events);
        Assert.Equal(f.Time.Now + TimeSpan.FromMinutes(10), store.Offers[UserId].ExpiresAt);
        Assert.Equal(10, store.Offers[UserId].Bet);
    }

    [Fact]
    public async Task HoldStore_DeletesTheOfferBeforeTheRespinIsPaid()
    {
        var store = new RecordingHoldStore();
        var f = new Fixture(holdStore: store);
        f.LosingSpinWithHold();
        var spin = await f.Service.SpinAsync(UserId, 10);
        var offerGoneWhenPaying = false;
        f.Ledger.BeforeSettle = () => offerGoneWhenPaying = !store.Offers.ContainsKey(UserId);
        await f.Service.ToggleHoldAsync(UserId, spin.Hold!.OfferId, 0);
        f.Random.Enqueue(StopOf(1, SlotSymbol.Lemon), StopOf(2, SlotSymbol.Lemon)); // the held lemon and two more: three lemons pay

        var respin = await f.Service.RespinAsync(UserId, spin.Hold.OfferId);

        Assert.Equal(SlotsStatus.Ok, respin.Status);
        Assert.True(offerGoneWhenPaying);
    }

    [Fact]
    public async Task HoldStore_WhoseDeleteFails_RefusesTheRespinAndKeepsTheOffer()
    {
        var store = new RecordingHoldStore();
        var f = new Fixture(holdStore: store);
        f.LosingSpinWithHold();
        var spin = await f.Service.SpinAsync(UserId, 10);
        var creditsBefore = f.Ledger.Credits.Count;
        store.FailDelete = true;

        var refused = await f.Service.RespinAsync(UserId, spin.Hold!.OfferId);

        Assert.Equal(SlotsStatus.Failed, refused.Status);
        Assert.Equal(creditsBefore, f.Ledger.Credits.Count);
        store.FailDelete = false;
        Assert.NotNull(await f.Service.ToggleHoldAsync(UserId, spin.Hold.OfferId, 0));
    }

    [Fact]
    public async Task HoldStore_WhoseSaveFails_DoesNotFailTheSpinOrTheToggle()
    {
        var store = new RecordingHoldStore { FailSave = true };
        var f = new Fixture(holdStore: store);
        f.LosingSpinWithHold();

        var spin = await f.Service.SpinAsync(UserId, 10);

        Assert.Equal(SlotsStatus.Ok, spin.Status);
        Assert.NotNull(spin.Hold);
        Assert.True((await f.Service.ToggleHoldAsync(UserId, spin.Hold.OfferId, 2))!.Held[2]);
        Assert.Contains(f.Logging.Messages, m => m.Contains("ERROR saving the hold offer"));
    }

    [Fact]
    public async Task HoldStore_LosesTheOfferAtTheNextSpin()
    {
        var store = new RecordingHoldStore();
        var f = new Fixture(holdStore: store);
        f.LosingSpinWithHold();
        await f.Service.SpinAsync(UserId, 10);
        f.LosingSpinWithoutHold();

        await f.Service.SpinAsync(UserId, 10);

        Assert.Empty(store.Offers);
    }

    [Fact]
    public async Task HoldStore_Default_KeepsTheOffersInMemoryAsBefore()
    {
        var f = new Fixture();
        f.LosingSpinWithHold();

        var spin = await f.Service.SpinAsync(UserId, 10);

        Assert.True((await f.Service.ToggleHoldAsync(UserId, spin.Hold!.OfferId, 0))!.Held[0]);
        f.Random.Enqueue(StopOf(1, SlotSymbol.Cherry), StopOf(2, SlotSymbol.Lemon));
        Assert.Equal(SlotsStatus.Ok, (await f.Service.RespinAsync(UserId, spin.Hold.OfferId)).Status);
    }

    [Fact]
    public async Task RestoreHold_PutsTheOfferBackWithItsHeldReelsAndExpiry_AndNewIdsStartAboveIt()
    {
        var f = new Fixture();
        f.LosingSpinWithHold();
        var spin = await f.Service.SpinAsync(UserId, 10);
        var other = new Fixture();
        var offer = new SlotsHoldOffer(7, spin.Result!, 10, [true, false, false], other.Time.Now + TimeSpan.FromMinutes(3));

        other.Service.RestoreHold(UserId, offer);

        Assert.Equal([true, true, false], (await other.Service.ToggleHoldAsync(UserId, 7, 1))!.Held);
        other.Time.Now += TimeSpan.FromMinutes(3);
        Assert.Null(await other.Service.ToggleHoldAsync(UserId, 7, 1));
        other.LosingSpinWithHold();
        Assert.Equal(8, (await other.Service.SpinAsync(UserId + 1, 10)).Hold!.OfferId);
    }

    [Fact]
    public async Task ReserveOfferId_NeverLowersTheCounter()
    {
        var f = new Fixture();

        f.Service.ReserveOfferId(5);
        f.Service.ReserveOfferId(3);
        f.LosingSpinWithHold();

        Assert.Equal(6, (await f.Service.SpinAsync(UserId, 10)).Hold!.OfferId);
    }

    [Fact]
    public async Task Stop_WaitsForAToggleThatIsSavingItsOffer()
    {
        var store = new RecordingHoldStore();
        var f = new Fixture(holdStore: store);
        f.LosingSpinWithHold();
        var spin = await f.Service.SpinAsync(UserId, 10);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.BlockSave = release.Task;
        var toggling = f.Service.ToggleHoldAsync(UserId, spin.Hold!.OfferId, 1);

        var stopping = f.Service.StopAsync();
        await Task.Delay(50);

        Assert.False(stopping.IsCompleted);
        release.SetResult();
        Assert.NotNull(await toggling);
        await stopping;
        Assert.Equal([false, true, false], store.Offers[UserId].Held);
    }

    [Fact]
    public async Task Stop_RefusesSpinsRespinsAndToggles()
    {
        var f = new Fixture();
        f.LosingSpinWithHold();
        var spin = await f.Service.SpinAsync(UserId, 10);

        await f.Service.StopAsync();

        Assert.Equal(SlotsStatus.Failed, (await f.Service.SpinAsync(UserId, 10)).Status);
        Assert.Equal(SlotsStatus.Failed, (await f.Service.RespinAsync(UserId, spin.Hold!.OfferId)).Status);
        Assert.Null(await f.Service.ToggleHoldAsync(UserId, spin.Hold.OfferId, 0));
        Assert.Equal(990, f.Ledger.Tokens);
    }

    #endregion

    #region Render failure (AC11)

    [Fact]
    public async Task Spin_WhenTheGifFails_StillSettlesAndReturnsTheResult()
    {
        var f = new Fixture(renderFails: true);
        f.Stops(SlotSymbol.Seven, SlotSymbol.Seven, SlotSymbol.Seven);

        var play = await f.Service.SpinAsync(UserId, 5);

        Assert.Equal(SlotsStatus.Ok, play.Status);
        Assert.Null(play.Gif);
        Assert.Equal(500, play.Payout);
        Assert.Equal(1_495, f.Ledger.Tokens);
        Assert.Contains(f.Logging.Messages, m => m.Contains("render"));
    }

    [Fact]
    public async Task Spin_WhenTheGifRenders_ReturnsItsBytes()
    {
        var f = new Fixture();
        f.LosingSpinWithoutHold();

        var play = await f.Service.SpinAsync(UserId, 5);

        Assert.Equal(new byte[] { 1, 2, 3 }, play.Gif);
    }

    [Fact]
    public async Task Spin_WithoutARenderer_SettlesWithoutAGifAndLogsNothing()
    {
        var f = new Fixture(noRenderer: true);
        f.Stops(SlotSymbol.Seven, SlotSymbol.Seven, SlotSymbol.Seven);

        var play = await f.Service.SpinAsync(UserId, 5);

        Assert.Equal(SlotsStatus.Ok, play.Status);
        Assert.Null(play.Gif);
        Assert.Equal(1_495, f.Ledger.Tokens);
        Assert.Empty(f.Logging.Messages);
    }

    #endregion

    #region Public posts (AC7, AC8)

    [Theory]
    [InlineData(SlotSymbol.Seven, SlotSymbol.Seven, SlotSymbol.Seven, true)]   // about 1 spin in 3,300
    [InlineData(SlotSymbol.Star, SlotSymbol.Star, SlotSymbol.Star, true)]      // about 1 in 1,200
    [InlineData(SlotSymbol.Cherry, SlotSymbol.Cherry, SlotSymbol.Cherry, true)] // about 1 in 2,200
    [InlineData(SlotSymbol.Bell, SlotSymbol.Bell, SlotSymbol.Bell, true)]      // about 1 in 270
    [InlineData(SlotSymbol.Grape, SlotSymbol.Grape, SlotSymbol.Grape, false)]  // about 1 in 120
    [InlineData(SlotSymbol.Seven, SlotSymbol.Lemon, SlotSymbol.Seven, false)]  // a pair, about 1 in 80
    [InlineData(SlotSymbol.Diamond, SlotSymbol.Diamond, SlotSymbol.Diamond, true)]
    public async Task Play_IsPostedPublicly_OnlyForRareWinsAndTheJackpot(SlotSymbol a, SlotSymbol b, SlotSymbol c, bool expected)
    {
        var f = new Fixture();
        f.Stops(a, b, c);

        var play = await f.Service.SpinAsync(UserId, 10);

        Assert.Equal(expected, play.PostPublicly);
    }

    [Fact]
    public void Refusal_IsNeverPostedPublicly()
    {
        Assert.False(SlotsPlay.Refused(SlotsStatus.Busy).PostPublicly);
    }

    #endregion
}
