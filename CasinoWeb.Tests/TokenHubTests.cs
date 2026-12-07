using System.Collections.Concurrent;
using CasinoWeb.Hubs;
using DiscordBot.Domain;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace CasinoWeb.Tests;

/// <summary>The member search, the gift and the token history over real SignalR clients, with the accounts and names in the fake casino table.</summary>
public sealed class TokenHubTests : IAsyncDisposable
{
    private const string Ann = "1001";
    private const string Bob = "1002";
    private const string Cid = "1003";

    private readonly CasinoWebFactory _factory = new();
    private readonly List<HubConnection> _connections = [];

    private FakeCasinoRepo Repo => _factory.Database.Repo;

    public async ValueTask DisposeAsync()
    {
        foreach (var connection in _connections)
            await connection.DisposeAsync();
        _factory.Dispose();
    }

    private sealed class Player(string id, HubConnection connection)
    {
        public string Id { get; } = id;

        public ConcurrentQueue<BalanceChangedDto> BalanceChanges { get; } = new();

        public HubConnection Connection { get; } = connection;
    }

    private async Task<Player> ConnectAsync(string id)
    {
        var connection = _factory.CreateHubConnection(await _factory.LogInAsAsync(id));
        var player = new Player(id, connection);
        connection.On<BalanceChangedDto>("BalanceChanged", player.BalanceChanges.Enqueue);
        _connections.Add(connection);
        await connection.StartAsync();
        return player;
    }

    /// <summary>One call a second at most is allowed per player; the test clock only moves when told to.</summary>
    private async Task<T> Call<T>(Player player, string method, params object?[] args)
    {
        _factory.Clock.Advance(TimeSpan.FromSeconds(2));
        return await player.Connection.InvokeCoreAsync<T>(method, args);
    }

    /// <summary>An account with a name, as the bot's member sync leaves it; a null name is a member who left.</summary>
    private void Account(string id, string? name, long tokens = 1000) =>
        Repo.Users[id] = new CasinoUser { UserID = id, Tokens = tokens, DisplayName = name, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };

    private async Task<string[]> Search(Player player, string text) =>
        [.. (await Call<MemberDto[]>(player, nameof(CasinoHub.MembersSearch), text)).Select(m => m.Name)];

    private Task<GiftResultDto> Gift(Player player, string recipient, long amount) =>
        Call<GiftResultDto>(player, nameof(CasinoHub.GiftTokens), recipient, amount);

    private Task<HistoryPageDto> History(Player player, int? beforeId = null) =>
        Call<HistoryPageDto>(player, nameof(CasinoHub.History), beforeId);

    private static async Task<T> WaitAsync<T>(Func<T?> probe)
        where T : class
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (probe() is { } found)
                return found;
            await Task.Delay(20);
        }

        throw new TimeoutException("The expected push never arrived.");
    }

    #region Search (AC2)

    [Fact]
    public async Task The_search_lists_members_whose_name_contains_the_text_with_names_starting_with_it_first()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann Search");
        Account("2001", "Zoe Sea");
        Account("2002", "Seamus");
        Account("2003", "Amy SEA");
        Account("2004", "Nobody");

        var found = await Search(ann, "sea");

        Assert.Equal(["Seamus", "Amy SEA", "Zoe Sea"], found);
    }

    [Fact]
    public async Task The_search_never_lists_the_member_themselves_or_accounts_without_a_name()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Annie");
        Account(Bob, "Annabel");
        Account(Cid, null);

        Assert.Equal(["Annabel"], await Search(ann, "ann"));
    }

    [Fact]
    public async Task The_search_takes_percent_and_underscore_literally()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        Account(Bob, "100% Bob");
        Account(Cid, "10000 Cid");
        Account("2001", "a_b");
        Account("2002", "axb");

        Assert.Equal(["100% Bob"], await Search(ann, "0%"));
        Assert.Equal(["a_b"], await Search(ann, "a_"));
    }

    [Fact]
    public async Task The_search_lists_at_most_ten_members()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        for (var i = 0; i < 12; i++)
            Account((2000 + i).ToString(), $"Member {i:00}");

        var found = await Search(ann, "member");

        Assert.Equal(10, found.Length);
        Assert.Equal("Member 00", found[0]);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a very long name that goes past thirty-two characters")]
    public async Task A_text_outside_two_to_thirty_two_characters_finds_nobody(string text)
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        Account(Bob, "A very long name that goes past thirty-two characters");
        Account(Cid, "Abe");

        Assert.Empty(await Search(ann, text));
    }

    [Fact]
    public async Task The_search_carries_the_recipient_id_as_text()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        Account("987654321098765432", "Big Id");

        var found = await Call<MemberDto[]>(ann, nameof(CasinoHub.MembersSearch), "big");

        var member = Assert.Single(found);
        Assert.Equal(new MemberDto("987654321098765432", "Big Id"), member);
    }

    #endregion

    #region Gift (AC3, AC4)

    [Fact]
    public async Task A_gift_moves_the_tokens_and_records_a_gift_row_on_both_sides()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann", 500);
        Account(Bob, "Bob", 100);

        var result = await Gift(ann, Bob, 150);

        Assert.Equal(new GiftResultDto("ok", 350, "Bob"), result);
        Assert.Equal(350, Repo.Users[Ann].Tokens);
        Assert.Equal(250, Repo.Users[Bob].Tokens);
        var sent = Assert.Single(Repo.Transactions, t => t.UserID == Ann && t.Kind == TransactionKind.Gift);
        Assert.Equal(-150, sent.Amount);
        Assert.Equal(Bob, sent.Details!["to"]);
        var received = Assert.Single(Repo.Transactions, t => t.UserID == Bob && t.Kind == TransactionKind.Gift);
        Assert.Equal(150, received.Amount);
        Assert.Equal(Ann, received.Details!["from"]);
    }

    [Fact]
    public async Task A_gift_logs_the_line_the_discord_command_logs()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann the Guild Name", 500);
        Account(Bob, "Bob", 100);

        await Gift(ann, Bob, 150);

        Assert.Contains(_factory.Logs.Lines, l => l.Message == "Token Gift: Ann the Guild Name gifted 150 tokens to Bob");
    }

    [Fact]
    public async Task A_gift_whose_balance_reads_fail_after_the_transfer_is_still_ok()
    {
        var ann = await ConnectAsync(Ann);
        var bob = await ConnectAsync(Bob);
        Account(Ann, "Ann", 500);
        Account(Bob, "Bob", 100);
        Repo.FailReadsAfterTransfer = true;

        var result = await Gift(ann, Bob, 150);

        Assert.Equal(new GiftResultDto("ok", null, "Bob"), result);
        Assert.Equal(350, Repo.Users[Ann].Tokens);
        Assert.Equal(250, Repo.Users[Bob].Tokens);
        Assert.Contains(_factory.Logs.Lines, l => l.Level == LogLevel.Error &&l.Message.Contains("after a gift"));
        Assert.Contains(_factory.Logs.Lines, l => l.Message == "Token Gift: Ann gifted 150 tokens to Bob");
        Assert.Empty(bob.BalanceChanges);
    }

    [Fact]
    public async Task A_recipient_with_the_page_open_gets_the_new_balance_and_who_sent_it()
    {
        var ann = await ConnectAsync(Ann);
        var bob = await ConnectAsync(Bob);
        Account(Ann, "Ann", 500);
        Account(Bob, "Bob", 100);

        await Gift(ann, Bob, 40);

        var notice = await WaitAsync(() => bob.BalanceChanges.TryPeek(out var n) ? n : null);
        Assert.Equal(new BalanceChangedDto(140, new GiftNoticeDto("Ann", 40)), notice);
        Assert.Empty(ann.BalanceChanges);
    }

    [Fact]
    public async Task A_recipient_with_two_tabs_open_gets_the_notice_in_both()
    {
        var ann = await ConnectAsync(Ann);
        var bob = await ConnectAsync(Bob);
        var bobSecondTab = await ConnectAsync(Bob);
        Account(Ann, "Ann", 500);
        Account(Bob, "Bob", 100);

        await Gift(ann, Bob, 40);

        await WaitAsync(() => bob.BalanceChanges.TryPeek(out var n) ? n : null);
        await WaitAsync(() => bobSecondTab.BalanceChanges.TryPeek(out var n) ? n : null);
    }

    [Theory]
    [InlineData(0, "invalidAmount")]
    [InlineData(-5, "invalidAmount")]
    [InlineData(501, "insufficientTokens")]
    public async Task A_gift_of_a_bad_amount_changes_nothing(long amount, string status)
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann", 500);
        Account(Bob, "Bob", 100);

        var result = await Gift(ann, Bob, amount);

        Assert.Equal(status, result.Status);
        Assert.Equal(500, Repo.Users[Ann].Tokens);
        Assert.Equal(100, Repo.Users[Bob].Tokens);
        Assert.DoesNotContain(Repo.Transactions, t => t.Kind == TransactionKind.Gift);
    }

    [Fact]
    public async Task A_gift_to_oneself_is_refused()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann", 500);

        var result = await Gift(ann, Ann, 10);

        Assert.Equal("self", result.Status);
        Assert.Equal(500, Repo.Users[Ann].Tokens);
    }

    [Theory]
    [InlineData("1003")]
    [InlineData("1004")]
    [InlineData("not-an-id")]
    [InlineData("-1002")]
    [InlineData("")]
    public async Task A_gift_to_someone_the_search_would_not_list_is_refused(string recipient)
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann", 500);
        Account(Bob, "Bob", 100);
        Account(Cid, null, 100);

        var result = await Gift(ann, recipient, 10);

        Assert.Equal("unknownRecipient", result.Status);
        Assert.Equal(500, Repo.Users[Ann].Tokens);
        Assert.Equal(100, Repo.Users[Cid].Tokens);
    }

    [Fact]
    public async Task A_recipient_id_written_with_leading_zeros_is_the_same_member()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann", 500);
        Account(Bob, "Bob", 100);

        var result = await Gift(ann, "0001002", 10);

        Assert.Equal("ok", result.Status);
        Assert.Equal(110, Repo.Users[Bob].Tokens);
    }

    [Fact]
    public async Task A_gift_while_the_casino_is_closed_is_refused()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann", 500);
        Account(Bob, "Bob", 100);
        _factory.BotSettings.Casino.Enabled = false;

        try
        {
            var refusal = await Assert.ThrowsAsync<Microsoft.AspNetCore.SignalR.HubException>(() => Gift(ann, Bob, 10));

            Assert.Contains(HubErrors.CasinoClosed, refusal.Message);
            Assert.Equal(500, Repo.Users[Ann].Tokens);
        }
        finally
        {
            _factory.BotSettings.Casino.Enabled = true;
        }
    }

    #endregion

    #region History (AC5)

    private static TokenTransaction Row(string user, long amount, TransactionKind kind, params (string Key, string Value)[] details) =>
        TokenTransaction.Create(user, amount, kind, details.ToDictionary(d => d.Key, d => d.Value));

    [Fact]
    public async Task The_history_is_newest_first_and_worded_like_the_discord_one()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        Account(Bob, "Bob");
        await Repo.InsertTransaction(Row(Ann, 100, TransactionKind.TokenInitialisation));
        await Repo.InsertTransaction(Row(Ann, -30, TransactionKind.Gift, ("to", Bob)));
        await Repo.InsertTransaction(Row(Ann, 12, TransactionKind.Game, ("game", "blackjack")));

        var page = await History(ann);

        Assert.False(page.HasMore);
        Assert.Equal(
            [("📈", "Won Blackjack", 12L), ("🎁", "Gift to Bob", -30L), ("🎯", "Account Created", 100L)],
            page.Rows.Select(r => (r.Emoji, r.Title, r.Amount)));
        Assert.All(page.Rows, r => Assert.Equal(DateTimeKind.Utc, r.CreatedAt.UtcDateTime.Kind));
    }

    [Fact]
    public async Task A_partner_or_admin_without_a_name_gets_the_fallback_title()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        Account(Bob, null);
        await Repo.InsertTransaction(Row(Ann, 30, TransactionKind.Gift, ("from", Bob)));
        await Repo.InsertTransaction(Row(Ann, -30, TransactionKind.Gift, ("to", "9999")));
        await Repo.InsertTransaction(Row(Ann, 500, TransactionKind.Admin, ("admin", Bob), ("action", "add")));
        await Repo.InsertTransaction(Row(Ann, 500, TransactionKind.Admin, ("admin", Bob), ("action", "set")));

        var page = await History(ann);

        Assert.Equal(["Tokens Set", "Tokens Added", "Gift Sent", "Gift Received"], page.Rows.Select(r => r.Title));
        Assert.Equal("This overrides past transactions", page.Rows[0].Description);
    }

    [Fact]
    public async Task The_history_holds_only_the_members_own_rows()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        await Repo.InsertTransaction(Row(Bob, 5, TransactionKind.DailyReward));
        await Repo.InsertTransaction(Row(Ann, 7, TransactionKind.DailyReward));

        var page = await History(ann);

        Assert.Equal([7L], page.Rows.Select(r => r.Amount));
    }

    [Fact]
    public async Task The_history_comes_twenty_rows_at_a_time_and_new_rows_never_repeat_or_skip_one()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        for (var i = 1; i <= 45; i++)
            await Repo.InsertTransaction(Row(Ann, i, TransactionKind.DailyReward));

        var first = await History(ann);
        Assert.Equal(Enumerable.Range(26, 20).Reverse().Select(i => (long)i), first.Rows.Select(r => r.Amount));
        Assert.True(first.HasMore);

        // Rows arrive between the pages, by a gift received and a daily reward.
        await Repo.InsertTransaction(Row(Ann, 100, TransactionKind.DailyReward));
        await Repo.InsertTransaction(Row(Ann, 101, TransactionKind.DailyReward));

        var second = await History(ann, first.Rows[^1].Id);
        Assert.Equal(Enumerable.Range(6, 20).Reverse().Select(i => (long)i), second.Rows.Select(r => r.Amount));
        Assert.True(second.HasMore);

        var third = await History(ann, second.Rows[^1].Id);
        Assert.Equal(Enumerable.Range(1, 5).Reverse().Select(i => (long)i), third.Rows.Select(r => r.Amount));
        Assert.False(third.HasMore);

        var again = await History(ann);
        Assert.Equal([101L, 100], again.Rows.Take(2).Select(r => r.Amount));
    }

    [Fact]
    public async Task Exactly_twenty_rows_have_no_next_page()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        for (var i = 1; i <= 20; i++)
            await Repo.InsertTransaction(Row(Ann, i, TransactionKind.DailyReward));

        var page = await History(ann);

        Assert.Equal(20, page.Rows.Count);
        Assert.False(page.HasMore);
    }

    [Fact]
    public async Task A_gift_shows_in_both_histories_with_the_other_members_name()
    {
        var ann = await ConnectAsync(Ann);
        var bob = await ConnectAsync(Bob);
        Account(Ann, "Ann", 500);
        Account(Bob, "Bob", 100);

        await Gift(ann, Bob, 25);

        Assert.Equal(("Gift to Bob", -25L), (await History(ann)).Rows.Select(r => (r.Title, r.Amount)).Single());
        Assert.Equal(("Gift from Ann", 25L), (await History(bob)).Rows.Select(r => (r.Title, r.Amount)).Single());
    }

    #endregion

    #region The name column is missing (AC15)

    private static PostgresException MissingColumn() =>
        new("column \"displayname\" does not exist", "ERROR", "ERROR", PostgresErrorCodes.UndefinedColumn);

    [Fact]
    public async Task While_the_bot_has_not_added_the_name_column_the_pages_use_fallback_names_and_the_search_is_empty()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann", 500);
        Account(Bob, "Bob", 100);
        await Repo.InsertTransaction(Row(Ann, 30, TransactionKind.Gift, ("from", Bob)));
        Repo.NameReadFailure = MissingColumn();

        Assert.Empty(await Search(ann, "bob"));
        Assert.Equal("unknownRecipient", (await Gift(ann, Bob, 10)).Status);
        var page = await History(ann);

        Assert.Equal(["Gift Received"], page.Rows.Select(r => r.Title));
        Assert.Equal(500, Repo.Users[Ann].Tokens);
    }

    [Fact]
    public async Task The_missing_column_is_warned_about_once_and_the_names_come_back_with_the_column()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann", 500);
        Account(Bob, "Bob", 100);
        Repo.NameReadFailure = MissingColumn();

        await Search(ann, "bob");
        await Search(ann, "bob");
        await History(ann);

        Assert.Single(_factory.Logs.Lines, l => l.Level == LogLevel.Warning && l.Message.Contains("DisplayName", StringComparison.Ordinal));

        Repo.NameReadFailure = null;
        Assert.Equal(["Bob"], await Search(ann, "bob"));
    }

    [Fact]
    public async Task Another_database_failure_is_not_taken_for_a_missing_column()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann", 500);
        Repo.NameReadFailure = new InvalidOperationException("The database is down.");

        await Assert.ThrowsAsync<Microsoft.AspNetCore.SignalR.HubException>(() => Search(ann, "bob"));
    }

    #endregion
}
