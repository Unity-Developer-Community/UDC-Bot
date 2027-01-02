using Discord;
using DiscordBot.Extensions;
using DiscordBot.Services.Server;

namespace DiscordBot.Tests.Services;

/// <summary>Needs Docker.</summary>
public class TemporaryChannelServiceTests(CasinoDatabaseFixture db) : IClassFixture<CasinoDatabaseFixture>
{
    [Theory]
    [InlineData(null, null, false, 24)]
    [InlineData(null, null, true, 28 * 24)]
    [InlineData(12, null, false, 12)]
    [InlineData(12, 1, false, 36)]
    [InlineData(null, 7, false, 168)]
    [InlineData(null, 60, false, 1440)]
    [InlineData(null, 7, true, 168)]
    [InlineData(null, 365, true, 8760)]
    public void ParseRetention_Accepts(int? hours, int? days, bool forum, int expected) =>
        Assert.Equal((expected, null), TemporaryChannelService.ParseRetention(hours, days, forum));

    [Theory]
    [InlineData(0, null, false)]
    [InlineData(-5, null, false)]
    [InlineData(null, 61, false)]
    [InlineData(24, null, true)]
    [InlineData(null, 366, true)]
    [InlineData(null, int.MaxValue, true)]
    public void ParseRetention_Refuses(int? hours, int? days, bool forum) =>
        Assert.NotNull(TemporaryChannelService.ParseRetention(hours, days, forum).Error);

    [Theory]
    [InlineData(1, "1 hour")]
    [InlineData(24, "24 hours")]
    [InlineData(50, "50 hours")]
    [InlineData(672, "28 days")]
    public void DurationText_IsReadable(int hours, string expected) => Assert.Equal(expected, TemporaryChannelService.DurationText(hours));

    [Fact]
    public void MissingPermissions_DependOnTheKindOfChannel()
    {
        var none = ChannelPermissions.None;
        Assert.Equal(["View Channel", "Read Message History", "Manage Threads"], TemporaryChannelService.MissingPermissions(none, forum: true, voice: false));
        Assert.Equal(["View Channel", "Read Message History", "Send Messages", "Manage Messages", "Connect"],
            TemporaryChannelService.MissingPermissions(none, forum: false, voice: true));

        var text = new ChannelPermissions(viewChannel: true, readMessageHistory: true, sendMessages: true, manageMessages: true);
        Assert.Empty(TemporaryChannelService.MissingPermissions(text, forum: false, voice: false));
    }

    [Fact]
    public void ResultLine_IsSilentWhenThereWasNothingToDo()
    {
        Assert.Null(TemporaryChannelService.ResultLine("Voice 1", 24, "messages older than", 0, 0, false, null));
        Assert.Equal("Deleted 12 messages older than 24 hours in Voice 1. More are waiting for the next run.",
            TemporaryChannelService.ResultLine("Voice 1", 24, "messages older than", 12, 0, true, null));
    }

    private static readonly TemporaryChannelService.CleanResult More = new(100, true, true, null);
    private static readonly TemporaryChannelService.CleanResult Stuck = new(0, false, true, null);

    private static async Task<(int Rounds, int Deleted, string? Error)> Repeat(Func<int, TemporaryChannelService.CleanResult> round)
    {
        int rounds = 0, deleted = 0;
        var error = await TemporaryChannelService.RepeatAsync(() => Task.FromResult(round(++rounds)), n => deleted += n, TimeSpan.Zero, default);
        return (rounds, deleted, error);
    }

    [Fact]
    public async Task Cleaning_RepeatsUntilNothingIsWaiting() =>
        Assert.Equal((21, 2007, null), await Repeat(n => n <= 20 ? More : new(7, true, false, null)));

    [Fact]
    public async Task Cleaning_SurvivesAnOutage() =>
        Assert.Equal((10, 600, null), await Repeat(n => n switch
        {
            3 => throw new HttpRequestException(),
            4 or 5 => TemporaryChannelService.CleanResult.Failed("not connected to Discord"),
            10 => TemporaryChannelService.CleanResult.Finished,
            _ => More,
        }));

    [Fact]
    public async Task Cleaning_GivesUpWithoutProgress()
    {
        var (rounds, deleted, error) = await Repeat(n => n == 1 ? More : Stuck);
        Assert.Equal((1 + TemporaryChannelService.MaxStuckRounds, 100), (rounds, deleted));
        Assert.NotNull(error);
    }

    [Fact]
    public async Task Cleaning_StopsWhenCancelled()
    {
        using var cts = new CancellationTokenSource();
        var rounds = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TemporaryChannelService.RepeatAsync(() =>
        {
            if (++rounds == 3)
                cts.Cancel();
            return Task.FromResult(More);
        }, _ => { }, TimeSpan.Zero, cts.Token));
        Assert.Equal(3, rounds);
    }

    [Fact]
    public async Task Repository_KeepsOneRowPerChannel()
    {
        var repo = db.Database.TemporaryChannelQuery;
        Assert.Null(await repo.Get("1"));

        await repo.Save("1", 24, "100");
        await repo.Save("1", 48, "200");
        await repo.Save("2", 672, TemporaryChannelProps.NoNotice);
        Assert.Equal([("1", 48, "200"), ("2", 672, "0")], (await repo.GetAll()).Select(c => (c.ChannelID, c.RetentionHours, c.NoticeID)));

        Assert.Null(await repo.ReplaceNotice("1", "100", "300")); // another notice took its place
        Assert.Equal("1", await repo.ReplaceNotice("1", "200", "300"));
        Assert.Equal("300", (await repo.Get("1"))!.NoticeID);

        await repo.Remove("1");
        Assert.Null(await repo.ReplaceNotice("1", "300", "400"));
        Assert.Equal("2", Assert.Single(await repo.GetAll()).ChannelID);
    }
}
