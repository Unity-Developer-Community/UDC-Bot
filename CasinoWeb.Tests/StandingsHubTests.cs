using System.Collections.Concurrent;
using CasinoWeb.Hubs;
using CasinoWeb.Tokens;
using DiscordBot.Domain;
using DiscordBot.Services.Fun.Casino;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CasinoWeb.Tests;

/// <summary>The statistics and the two leaderboards over real SignalR clients, with the accounts, names and game rows in the fake casino tables.</summary>
public sealed class StandingsHubTests : IAsyncDisposable
{
    private const string Ann = "1001";
    private const string Bob = "1002";

    private readonly CasinoWebFactory _factory = new();
    private readonly List<HubConnection> _connections = [];

    private FakeCasinoRepo Repo => _factory.Database.Repo;

    public async ValueTask DisposeAsync()
    {
        foreach (var connection in _connections)
            await connection.DisposeAsync();
        _factory.Dispose();
    }

    private async Task<HubConnection> ConnectAsync(string id)
    {
        var connection = _factory.CreateHubConnection(await _factory.LogInAsAsync(id));
        _connections.Add(connection);
        await connection.StartAsync();
        return connection;
    }

    /// <summary>One call a second at most is allowed per player; the test clock only moves when told to.</summary>
    private async Task<T> Call<T>(HubConnection player, string method, params object?[] args)
    {
        _factory.Clock.Advance(TimeSpan.FromSeconds(2));
        return await player.InvokeCoreAsync<T>(method, args);
    }

    private void Account(string id, string? name, long tokens = 1000) =>
        Repo.Users[id] = new CasinoUser { UserID = id, Tokens = tokens, DisplayName = name, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };

    /// <summary>Finished games of a member: the net amount of a <c>Game</c> transaction, as every game records it.</summary>
    private void Played(string userId, string game, long net, int times = 1)
    {
        for (var i = 0; i < times; i++)
            Repo.InsertTransaction(TokenTransaction.Create(userId, net, TransactionKind.Game, new Dictionary<string, string> { ["game"] = game })).GetAwaiter().GetResult();
    }

    private Task<GameStatisticDto[]> Statistics(HubConnection player) => Call<GameStatisticDto[]>(player, nameof(CasinoHub.Statistics));

    private Task<TokenLeaderboardDto> Tokens(HubConnection player) => Call<TokenLeaderboardDto>(player, nameof(CasinoHub.TokenLeaderboard));

    private Task<GameLeaderboardDto> Games(HubConnection player, string? game = null) => Call<GameLeaderboardDto>(player, nameof(CasinoHub.GameLeaderboard), game);

    /// <summary>Twelve players, <c>Player 0</c> to <c>Player 11</c>: the higher the number, the more tokens and the better the score in <paramref name="game"/>.</summary>
    private void Twelve(string game)
    {
        for (var i = 0; i < 12; i++)
        {
            var id = (3000 + i).ToString();
            Account(id, $"Player {i}", 100 * (i + 1));
            Played(id, game, 10, i + 1);
        }
    }

    #region Statistics (AC6)

    [Fact]
    public async Task The_statistics_list_each_game_with_the_numbers_of_the_discord_command_most_played_first()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        Played(Ann, "Texas Hold'em", 100);
        Played(Ann, "Texas Hold'em", -20);
        Played(Ann, "Slots", 50);
        Played(Ann, "Slots", -10, 3);
        Played(Ann, "Blackjack", -5);
        Played(Bob, "Slots", 9_999, 7);

        var statistics = await Statistics(ann);

        Assert.Equal(
            [
                new GameStatisticDto("Slots", 4, 1, 3, 25, 20, 5),
                new GameStatisticDto("Texas Hold'em", 2, 1, 1, 50, 80, 40),
                new GameStatisticDto("Blackjack", 1, 0, 1, 0, -5, -5),
            ],
            statistics);
    }

    [Fact]
    public async Task The_statistics_match_what_the_bot_computes_on_the_same_rows()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        Played(Ann, "Rock Paper Scissors", 30, 2);
        Played(Ann, "Rock Paper Scissors", -30);
        Played(Ann, "Poker", -15, 4);
        Played(Ann, "rock paper scissors", 5);

        var web = await Statistics(ann);
        var bot = await _factory.Services.GetRequiredService<CasinoService>().GetGameStatistics(Ann);

        Assert.Equal([.. bot.Select(GameStatisticDto.From)], web);
    }

    [Fact]
    public async Task A_member_who_never_played_has_no_statistics()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        Played(Bob, "Slots", 10);

        Assert.Empty(await Statistics(ann));
    }

    [Fact]
    public async Task The_statistics_of_a_failing_database_are_an_error_not_an_empty_list()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        Played(Ann, "Slots", 10);
        Repo.FailTransactionReads = true;

        await Assert.ThrowsAsync<HubException>(() => Statistics(ann));
    }

    #endregion

    #region Token leaderboard (AC7)

    [Fact]
    public async Task The_token_leaderboard_lists_the_fifteen_richest_and_the_members_own_row_when_outside_them()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann", 5);
        for (var i = 0; i < 16; i++)
            Account((2000 + i).ToString(), $"Rich {i:00}", 1_000 - i);

        var board = await Tokens(ann);

        Assert.Equal(17, board.TotalPlayers);
        Assert.Equal(15, board.Top.Count);
        Assert.Equal(new TokenStandingDto(1, "Rich 00", 1_000, false), board.Top[0]);
        Assert.Equal(new TokenStandingDto(15, "Rich 14", 986, false), board.Top[14]);
        Assert.Equal(new TokenStandingDto(17, "Ann", 5, true), board.You);
    }

    [Fact]
    public async Task A_member_inside_the_top_is_marked_there_and_has_no_extra_row()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann", 900);
        Account(Bob, "Bob", 100);

        var board = await Tokens(ann);

        Assert.Null(board.You);
        Assert.Equal([new TokenStandingDto(1, "Ann", 900, true), new TokenStandingDto(2, "Bob", 100, false)], board.Top);
    }

    [Fact]
    public async Task Equal_balances_are_ranked_by_account()
    {
        var ann = await ConnectAsync(Ann);
        Account("1009", "Nine", 300);
        Account("1003", "Three", 300);
        Account(Ann, "Ann", 300);
        Account("1005", "Five", 300);

        var board = await Tokens(ann);

        Assert.Equal(["Ann", "Three", "Five", "Nine"], board.Top.Select(r => r.Name));
    }

    [Fact]
    public async Task A_member_without_a_stored_name_shows_as_discords_unknown_user()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann", 900);
        Account(Bob, null, 100);

        var board = await Tokens(ann);

        Assert.Equal("Unknown User", board.Top[1].Name);
    }

    [Fact]
    public async Task The_token_leaderboard_is_computed_once_a_minute()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann", 900);
        Account(Bob, "Bob", 100);
        Assert.Equal(900, (await Tokens(ann)).Top[0].Tokens);

        Repo.Users[Ann].Tokens = 50;
        Assert.Equal(900, (await Tokens(ann)).Top[0].Tokens);

        _factory.Clock.Advance(LeaderboardService.CacheLifetime);
        Assert.Equal("Bob", (await Tokens(ann)).Top[0].Name);
    }

    #endregion

    #region Game leaderboard (AC7)

    [Fact]
    public async Task The_game_leaderboard_ranks_by_score_lists_nine_and_adds_the_members_own_row_when_outside()
    {
        var ann = await ConnectAsync("3000");
        Twelve("Slots");

        var board = await Games(ann);

        Assert.Equal(12, board.TotalPlayers);
        Assert.Equal(9, board.Top.Count);
        Assert.Equal(["Player 11", "Player 10", "Player 9", "Player 8", "Player 7", "Player 6", "Player 5", "Player 4", "Player 3"], board.Top.Select(r => r.Name));
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9], board.Top.Select(r => r.Rank));
        var you = Assert.IsType<GameStandingDto>(board.You);
        Assert.Equal(12, you.Rank);
        Assert.Equal("Player 0", you.Name);
        Assert.True(you.IsYou);
    }

    [Fact]
    public async Task A_standing_has_the_fields_of_the_discord_leaderboard()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        Played(Ann, "Slots", 40, 3);
        Played(Ann, "Slots", -10);

        var standing = Assert.Single((await Games(ann)).Top);

        Assert.Equal(new GameStandingDto(1, "Ann", 75 * Math.Log10(5), 4, 3, 1, 75, 110, true), standing);
    }

    [Fact]
    public async Task A_filter_counts_only_the_games_of_that_name_and_all_counts_every_game()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        Account(Bob, "Bob");
        Played(Ann, "Slots", 10, 3);
        Played(Ann, "Blackjack", -5);
        Played(Bob, "Blackjack", 5);

        var all = await Games(ann);
        var slots = await Games(ann, "Slots");
        var blackjack = await Games(ann, "Blackjack");

        Assert.Equal(2, all.TotalPlayers);
        Assert.Equal(4, all.Top.Single(r => r.Name == "Ann").TotalGames);
        Assert.Equal(["Ann"], slots.Top.Select(r => r.Name));
        Assert.Equal(3, slots.Top[0].TotalGames);
        Assert.Equal(["Bob", "Ann"], blackjack.Top.Select(r => r.Name));
    }

    [Theory]
    [InlineData("Slots")]
    [InlineData("Blackjack")]
    [InlineData("Texas Hold'em")]
    [InlineData("Rock Paper Scissors")]
    [InlineData("Poker")]
    public async Task Every_game_of_the_filter_is_accepted(string game)
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        Played(Ann, game, 10);

        Assert.Single((await Games(ann, game)).Top);
    }

    [Theory]
    [InlineData("slots")]
    [InlineData("Roulette")]
    [InlineData("")]
    [InlineData(" Slots")]
    [InlineData("Slots' OR 1=1 --")]
    public async Task Any_other_filter_is_refused_before_anything_is_read(string game)
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        Played(Ann, "Slots", 10);

        var refusal = await Assert.ThrowsAsync<HubException>(() => Games(ann, game));

        Assert.Contains(HubErrors.UnknownGame, refusal.Message);
        Assert.Equal(0, Repo.TransactionsOfTypeReads);
    }

    [Fact]
    public async Task Each_filter_is_computed_once_a_minute_however_many_members_ask()
    {
        var ann = await ConnectAsync(Ann);
        var bob = await ConnectAsync(Bob);
        Account(Ann, "Ann");
        Account(Bob, "Bob");
        Played(Ann, "Slots", 10);

        await Games(ann);
        await Games(bob);
        await Games(ann);
        Assert.Equal(1, Repo.TransactionsOfTypeReads);

        await Games(ann, "Slots");
        await Games(bob, "Slots");
        Assert.Equal(2, Repo.TransactionsOfTypeReads);

        Played(Bob, "Slots", 10, 5);
        _factory.Clock.Advance(LeaderboardService.CacheLifetime);
        Assert.Equal("Bob", (await Games(ann)).Top[0].Name);
        Assert.Equal(3, Repo.TransactionsOfTypeReads);
    }

    [Fact]
    public async Task Members_asking_at_the_same_moment_share_one_computation()
    {
        var connections = new List<HubConnection>();
        foreach (var id in new[] { Ann, Bob, "1003", "1004" })
        {
            Account(id, $"Member {id}");
            Played(id, "Slots", 10);
            connections.Add(await ConnectAsync(id));
        }

        var boards = new ConcurrentBag<GameLeaderboardDto>();
        await Task.WhenAll(connections.Select(async c => boards.Add(await Games(c))));

        Assert.Equal(4, boards.Count);
        Assert.Equal(1, Repo.TransactionsOfTypeReads);
    }

    [Fact]
    public async Task A_failed_computation_is_not_kept()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        Played(Ann, "Slots", 10);
        Repo.FailTransactionReads = true;
        await Assert.ThrowsAsync<HubException>(() => Games(ann));

        Repo.FailTransactionReads = false;

        Assert.Single((await Games(ann)).Top);
    }

    [Fact]
    public async Task A_missing_name_column_shows_every_name_as_unknown_and_still_ranks()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        Played(Ann, "Slots", 10);
        Repo.NameReadFailure = new PostgresException("column \"displayname\" does not exist", "ERROR", "ERROR", PostgresErrorCodes.UndefinedColumn);

        var tokens = await Tokens(ann);
        var games = await Games(ann);

        Assert.Equal("Unknown User", tokens.Top[0].Name);
        Assert.Equal("Unknown User", games.Top[0].Name);
        Assert.True(games.Top[0].IsYou);
    }

    #endregion

    [Fact]
    public async Task The_statistics_and_leaderboards_are_refused_while_the_casino_is_closed()
    {
        var ann = await ConnectAsync(Ann);
        Account(Ann, "Ann");
        _factory.BotSettings.Casino.Enabled = false;

        try
        {
            Assert.Contains(HubErrors.CasinoClosed, (await Assert.ThrowsAsync<HubException>(() => Statistics(ann))).Message);
            Assert.Contains(HubErrors.CasinoClosed, (await Assert.ThrowsAsync<HubException>(() => Tokens(ann))).Message);
            Assert.Contains(HubErrors.CasinoClosed, (await Assert.ThrowsAsync<HubException>(() => Games(ann))).Message);
        }
        finally
        {
            _factory.BotSettings.Casino.Enabled = true;
        }
    }
}
