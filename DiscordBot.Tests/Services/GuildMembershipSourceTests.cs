using System.Net;
using System.Net.Http.Headers;
using DiscordBot.Services;

namespace DiscordBot.Tests.Services;

public class GuildMembershipSourceTests
{
    private const string UnknownMember = """{"message": "Unknown Member", "code": 10007}""";

    private readonly Handler _handler = new();

    private Task<Membership> LookUp(CancellationToken cancel = default) =>
        new GuildMembershipSource(new HttpClient(_handler), "secret", 5, () => null).LookUpAsync(42, cancel);

    [Fact]
    public async Task Member_IsFound_ThroughTheMemberEndpoint()
    {
        _handler.Answer(HttpStatusCode.OK, "{}");

        Assert.Equal(Membership.Member, await LookUp());
        var request = Assert.Single(_handler.Requests);
        Assert.Equal("https://discord.com/api/v10/guilds/5/members/42", request.Url);
        Assert.Equal("Bot secret", request.Authorization);
    }

    [Theory]
    [InlineData(UnknownMember)]
    [InlineData("""{"message": "Unknown User", "code": 10013}""")]
    public async Task UnknownMemberOrUser_IsGone(string body)
    {
        _handler.Answer(HttpStatusCode.NotFound, body);
        Assert.Equal(Membership.Gone, await LookUp());
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, """{"message": "Unknown Guild", "code": 10004}""")]
    [InlineData(HttpStatusCode.NotFound, """{"message": "404: Not Found", "code": 0}""")]
    [InlineData(HttpStatusCode.NotFound, "<html>not found</html>")]
    [InlineData(HttpStatusCode.NotFound, "")]
    [InlineData(HttpStatusCode.NotFound, "[]")]
    [InlineData(HttpStatusCode.Unauthorized, """{"message": "401: Unauthorized", "code": 0}""")]
    [InlineData(HttpStatusCode.Forbidden, """{"message": "Missing Access", "code": 50001}""")]
    [InlineData(HttpStatusCode.InternalServerError, UnknownMember)]
    [InlineData(HttpStatusCode.BadGateway, "")]
    public async Task AnythingElse_IsNoAnswer(HttpStatusCode status, string body)
    {
        _handler.Answer(status, body);
        Assert.Equal(Membership.Unknown, await LookUp());
    }

    [Fact]
    public async Task ErrorsAndTimeouts_AreNoAnswer()
    {
        _handler.Error = new HttpRequestException("no route");
        Assert.Equal(Membership.Unknown, await LookUp());
        _handler.Error = new TaskCanceledException("timed out");
        Assert.Equal(Membership.Unknown, await LookUp());
    }

    [Fact]
    public async Task Shutdown_IsNotAnAnswer()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LookUp(cts.Token));
    }

    [Fact]
    public async Task RateLimited_WaitsAndAsksAgain()
    {
        _handler.Answer(HttpStatusCode.TooManyRequests, "{}", retryAfter: TimeSpan.Zero);
        _handler.Answer(HttpStatusCode.NotFound, UnknownMember);

        Assert.Equal(Membership.Gone, await LookUp());
        Assert.Equal(2, _handler.Requests.Count);
    }

    [Fact]
    public async Task RateLimitedForLong_IsNoAnswer()
    {
        _handler.Answer(HttpStatusCode.TooManyRequests, "{}", retryAfter: TimeSpan.FromHours(1));
        Assert.Equal(Membership.Unknown, await LookUp());
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(4, false)] // One member isn't downloaded yet.
    [InlineData(0, false)] // Outage.
    public void MemberList_IsOnlyUsedWhenComplete(int memberCount, bool complete)
    {
        var ids = new HashSet<ulong> { 1, 2, 3 };
        Assert.Equal(complete ? ids : null, GuildMembershipSource.IfComplete(ids, memberCount, botId: 3));
    }

    [Fact]
    public void MemberList_WithoutTheBotItself_IsNotUsed() =>
        Assert.Null(GuildMembershipSource.IfComplete(new HashSet<ulong> { 1, 2 }, 2, botId: 3));

    private sealed class Handler : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> _answers = new();
        public List<(string Url, string? Authorization)> Requests { get; } = [];
        public Exception? Error { get; set; }

        public void Answer(HttpStatusCode status, string body, TimeSpan? retryAfter = null)
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(body) };
            if (retryAfter is { } wait)
                response.Headers.RetryAfter = new RetryConditionHeaderValue(wait);
            _answers.Enqueue(response);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString()));
            return Error != null ? throw Error : Task.FromResult(_answers.Dequeue());
        }
    }
}
