using System.Reflection;
using Discord;
using DiscordBot.Services.Server;

namespace DiscordBot.Tests.Services;

public class QuoteServiceTests
{
    private const ulong Guild = 1, Member = 2, Channel = 10, Thread = 11, Elsewhere = 20;

    private static readonly ChannelPermissions Reads = new(viewChannel: true, readMessageHistory: true);

    private static Task<bool> CanRead(IChannel source, ChannelPermissions permissions, IGuildChannel? parent = null,
        bool inThread = false, bool complaint = false, ulong destination = Elsewhere)
    {
        var member = Fake.Create<IGuildUser>(new() { ["get_Id"] = Member, ["GetPermissions"] = permissions });
        return QuoteService.CanReadAsync(member, Guild, source, destination,
            id => Task.FromResult(id == Channel ? parent : null),
            (_, _) => Task.FromResult(inThread), _ => complaint);
    }

    private static T Make<T>(ulong id = Channel, ulong guild = Guild, ThreadType type = ThreadType.PublicThread,
        ulong? parent = null) where T : class =>
        Fake.Create<T>(new() { ["get_Id"] = id, ["get_GuildId"] = guild, ["get_Type"] = type, ["get_CategoryId"] = parent });

    private static IThreadChannel MakeThread(ThreadType type) => Make<IThreadChannel>(Thread, type: type, parent: Channel);

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public async Task Channel_NeedsViewAndHistory(bool view, bool history, bool expected) =>
        Assert.Equal(expected, await CanRead(Make<ITextChannel>(),
            new ChannelPermissions(viewChannel: view, readMessageHistory: history)));

    [Fact]
    public async Task Channel_OfAnotherServer_OrNone_IsRefused()
    {
        Assert.False(await CanRead(Make<ITextChannel>(guild: 99), Reads));
        Assert.False(await CanRead(Make<IDMChannel>(), Reads));
    }

    [Fact]
    public async Task VoiceChat_AlsoNeedsConnect()
    {
        Assert.False(await CanRead(Make<IVoiceChannel>(), Reads));
        Assert.True(await CanRead(Make<IVoiceChannel>(), new ChannelPermissions(viewChannel: true, readMessageHistory: true, connect: true)));
    }

    [Fact]
    public async Task PublicThread_FollowsItsParent()
    {
        var thread = MakeThread(ThreadType.PublicThread);
        Assert.True(await CanRead(thread, Reads, Make<IForumChannel>()));
        Assert.False(await CanRead(thread, ChannelPermissions.None, Make<IForumChannel>()));
        // The parent is unknown.
        Assert.False(await CanRead(thread, Reads));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public async Task PrivateThread_AlsoNeedsMembershipOrManageThreads(bool inThread, bool managesThreads, bool expected)
    {
        var permissions = new ChannelPermissions(viewChannel: true, readMessageHistory: true, manageThreads: managesThreads);

        Assert.Equal(expected, await CanRead(MakeThread(ThreadType.PrivateThread), permissions, Make<ITextChannel>(), inThread));
    }

    [Fact]
    public async Task ComplaintTicket_IsOnlyQuotedWithinItself()
    {
        var ticket = Make<ITextChannel>();
        Assert.False(await CanRead(ticket, Reads, complaint: true));
        Assert.True(await CanRead(ticket, Reads, complaint: true, destination: Channel));
        // A thread of a ticket, quoted into the ticket, is still another channel.
        Assert.False(await CanRead(MakeThread(ThreadType.PublicThread), Reads, ticket, complaint: true, destination: Channel));
    }

    [Theory]
    [InlineData("123", null, null, 123UL)]
    [InlineData("https://discord.com/channels/1/2/3", 1UL, 2UL, 3UL)]
    [InlineData("<https://ptb.discordapp.com/channels/1/2/3>", 1UL, 2UL, 3UL)]
    public void TryParse_ReadsIdsAndLinks(string text, ulong? guild, ulong? channel, ulong message)
    {
        Assert.True(QuoteService.TryParse(text, out var guildId, out var channelId, out var messageId));
        Assert.Equal((guild, channel, message), (guildId, channelId, messageId));
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("https://example.com/channels/1/2/3")]
    [InlineData("https://discord.com/channels/@me/2/3")]
    public void TryParse_RefusesAnythingElse(string text) =>
        Assert.False(QuoteService.TryParse(text, out _, out _, out _));

    /// <summary>A Discord object that only answers the members it is given.</summary>
    public class Fake : DispatchProxy
    {
        private Dictionary<string, object?> _values = [];

        public static T Create<T>(Dictionary<string, object?> values) where T : class
        {
            var fake = Create<T, Fake>();
            ((Fake)(object)fake)._values = values;
            return fake;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            _values.TryGetValue(method!.Name, out var value) ? value : throw new NotSupportedException(method.Name);
    }
}
