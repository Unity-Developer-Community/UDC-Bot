using System.Reflection;
using Discord;
using DiscordBot.Services.Logging;
using DiscordBot.Services.Server;
using DiscordBot.Settings;

namespace DiscordBot.Tests.Services;

public class LogChannelsTests
{
    private const ulong Announce = 1, Member = 2, Audit = 3, Startup = 4, Moderation = 5;

    private static ChannelInfo Info(ulong id) => new() { Id = id };

    private static ChannelSettings Channels(ulong member = 0, ulong audit = 0, ulong startup = 0, ulong moderation = 0) => new()
    {
        BotAnnouncement = Info(Announce),
        MemberLog = member != 0 ? Info(member) : null,
        MessageAudit = audit != 0 ? Info(audit) : null,
        Startup = startup != 0 ? Info(startup) : null,
        ModerationLog = moderation != 0 ? Info(moderation) : null,
    };

    private static readonly Func<ulong, bool> AllExist = _ => true;

    [Theory]
    [InlineData(LogTopic.General)]
    [InlineData(LogTopic.MessageAudit)]
    [InlineData(LogTopic.MemberLog)]
    [InlineData(LogTopic.Startup)]
    [InlineData(LogTopic.Moderation)]
    public void ResolveId_FallsBackToBotAnnouncement_WhenTopicUnset(LogTopic topic) =>
        Assert.Equal(Announce, LogChannels.ResolveId(Channels(), topic, AllExist));

    [Theory]
    [InlineData(LogTopic.MessageAudit, Audit)]
    [InlineData(LogTopic.MemberLog, Member)]
    [InlineData(LogTopic.Startup, Startup)]
    [InlineData(LogTopic.Moderation, Moderation)]
    public void ResolveId_UsesTopicChannel_WhenConfigured(LogTopic topic, ulong expected) =>
        Assert.Equal(expected, LogChannels.ResolveId(Channels(Member, Audit, Startup, Moderation), topic, AllExist));

    [Fact]
    public void ResolveId_General_IgnoresTopicChannels() =>
        Assert.Equal(Announce, LogChannels.ResolveId(Channels(Member, Audit, Startup, Moderation), LogTopic.General, AllExist));

    [Fact]
    public void ResolveId_FallsBack_WhenTopicChannelIsNotFound() =>
        Assert.Equal(Announce, LogChannels.ResolveId(Channels(audit: Audit), LogTopic.MessageAudit, id => id != Audit));

    [Fact]
    public void ResolveId_ReturnsZero_WithoutAnyChannel() =>
        Assert.Equal(0ul, LogChannels.ResolveId(new ChannelSettings(), LogTopic.Startup, AllExist));

    [Fact]
    public void IsLogChannel_CoversBotAnnouncementAndEveryConfiguredTopic()
    {
        var channels = Channels(Member, Audit, Startup, Moderation);
        foreach (var id in new[] { Announce, Member, Audit, Startup, Moderation })
            Assert.True(LogChannels.IsLogChannel(channels, id));
        Assert.False(LogChannels.IsLogChannel(channels, 99));
    }

    [Fact]
    public void IsLogChannel_IgnoresUnsetTopicsAndZero()
    {
        var channels = Channels(audit: Audit);
        Assert.False(LogChannels.IsLogChannel(channels, Member));
        Assert.False(LogChannels.IsLogChannel(channels, 0));
    }

    [Fact]
    public void SweptChannels_LogChannelsAndAutoMod_EachOnce()
    {
        var channels = Channels(member: Member, audit: Audit, moderation: Announce);
        channels.AutoMod = Info(6);

        Assert.Equal([("BotAnnouncement", Announce), ("MemberLog", Member), ("MessageAudit", Audit), ("AutoMod", 6ul)],
            LogChannels.SweptChannels(channels));
        Assert.Empty(LogChannels.SweptChannels(new ChannelSettings()));
    }

    #region Complaint channels

    private const ulong OpenCategory = 20, ClosedCategory = 21, OtherCategory = 22, Parent = 30;

    private static readonly ChannelSettings Complaints = new()
    {
        ComplaintCategoryId = OpenCategory,
        ComplaintPrefix = "Complaint",
        ClosedComplaintCategoryId = ClosedCategory,
        ClosedComplaintPrefix = "Closed-",
    };

    private static bool IsComplaint(IChannel? channel, IChannel? parent = null, ChannelSettings? settings = null) =>
        LogChannels.IsComplaintChannel(settings ?? Complaints, channel, id => id == Parent ? parent : null);

    [Theory]
    [InlineData("anything", OpenCategory, true)]
    [InlineData("anything", ClosedCategory, true)]
    [InlineData("complaint-1a2b3c4d", OtherCategory, true)]
    [InlineData("closed-complaint-1a2b3c4d", null, true)]
    [InlineData("general", OtherCategory, false)]
    [InlineData("general", null, false)]
    [InlineData("no-complaint", OtherCategory, false)]
    public void ComplaintChannel_ByCategoryOrPrefix_ThreadsFollowTheirParent(string name, ulong? category, bool expected)
    {
        var channel = FakeChannel.Create<ITextChannel>(name, category);

        Assert.Equal(expected, IsComplaint(channel));
        Assert.Equal(expected, IsComplaint(FakeChannel.Create<IThreadChannel>("a thread", Parent), channel));
    }

    [Fact]
    public void ComplaintChannel_ThreadNameDoesNotCount()
    {
        var general = FakeChannel.Create<ITextChannel>("general", OtherCategory);
        Assert.False(IsComplaint(FakeChannel.Create<IThreadChannel>("closed-beta feedback", Parent), general));
    }

    [Fact]
    public void ComplaintChannel_PrefixWithSpace_MatchesDiscordsForm() =>
        Assert.True(IsComplaint(FakeChannel.Create<ITextChannel>("my-ticket-1a2b", null), settings: new() { ComplaintPrefix = "My Ticket" }));

    [Fact]
    public void ComplaintChannel_NothingConfigured_NeverMatches()
    {
        Assert.False(IsComplaint(FakeChannel.Create<ITextChannel>("general", 0), settings: new()));
        Assert.False(IsComplaint(FakeChannel.Create<ITextChannel>("general", null), settings: new()));
        Assert.False(IsComplaint(null));
    }

    [Theory]
    [InlineData(PermValue.Allow, false, true)]
    [InlineData(PermValue.Deny, true, false)]
    [InlineData(PermValue.Inherit, true, true)]
    [InlineData(PermValue.Inherit, false, false)]
    [InlineData(null, true, true)]
    [InlineData(null, false, false)]
    public void PublicChannel_TheEveryoneOverwriteDecides_ElseTheRole(PermValue? overwrite, bool roleCanView, bool expected) =>
        Assert.Equal(expected, IsPublic(FakeChannel.Create<ITextChannel>("general", OtherCategory, overwrite, roleCanView)));

    [Theory]
    [InlineData(null, true, true)]
    [InlineData(null, false, false)]
    [InlineData(PermValue.Inherit, true, true)]
    [InlineData(PermValue.Inherit, false, false)]
    [InlineData(PermValue.Allow, false, true)]
    [InlineData(PermValue.Deny, true, false)]
    public void PublicChannel_Voice_AlsoNeedsEveryoneToConnect(PermValue? overwrite, bool roleCanConnect, bool expected)
    {
        Assert.Equal(expected, IsPublic(FakeChannel.Create<IVoiceChannel>("lounge", OtherCategory,
            connectOverwrite: overwrite, roleCanConnect: roleCanConnect)));
        Assert.Equal(expected, IsPublic(FakeChannel.Create<IStageChannel>("stage", OtherCategory,
            connectOverwrite: overwrite, roleCanConnect: roleCanConnect)));
    }

    [Fact]
    public void PublicChannel_Voice_ThatEveryoneCannotView_IsNot_EvenWhenTheyMayConnect() =>
        Assert.False(IsPublic(FakeChannel.Create<IVoiceChannel>("lounge", OtherCategory, viewOverwrite: PermValue.Deny,
            connectOverwrite: PermValue.Allow)));

    [Theory]
    [InlineData(ThreadType.PublicThread, PermValue.Allow, true)]
    [InlineData(ThreadType.NewsThread, PermValue.Allow, true)]
    [InlineData(ThreadType.PublicThread, PermValue.Deny, false)]
    [InlineData(ThreadType.PrivateThread, PermValue.Allow, false)]
    public void PublicChannel_Thread_FollowsItsParent_UnlessPrivate(ThreadType type, PermValue parentView, bool expected)
    {
        var parent = FakeChannel.Create<ITextChannel>("general", OtherCategory, parentView, roleCanView: false);

        Assert.Equal(expected, IsPublic(FakeChannel.Create<IThreadChannel>("a thread", Parent, threadType: type), parent));
    }

    [Fact]
    public void PublicChannel_UnknownChannelOrParent_IsNot()
    {
        Assert.False(IsPublic(null));
        Assert.False(IsPublic(FakeChannel.Create<IThreadChannel>("a thread", Parent, threadType: ThreadType.PublicThread)));
        Assert.False(IsPublic(FakeChannel.Create<IThreadChannel>("a thread", null, threadType: ThreadType.PublicThread)));
    }

    [Theory]
    [InlineData("anything", OpenCategory)]
    [InlineData("anything", ClosedCategory)]
    [InlineData("closed-1a2b3c4d", OtherCategory)]
    public void PublicChannel_Ticket_IsNot_EvenWithOpenPermissions(string name, ulong category)
    {
        var ticket = FakeChannel.Create<ITextChannel>(name, category, PermValue.Allow);

        Assert.False(IsPublic(ticket));
        Assert.False(IsPublic(FakeChannel.Create<IThreadChannel>("a thread", Parent, threadType: ThreadType.PublicThread), ticket));
    }

    [Theory]
    [InlineData(PermValue.Allow, true)]
    [InlineData(PermValue.Deny, false)]
    public void DeletedThread_Uncached_FollowsTheForumFoundByItsTags(PermValue forumView, bool expected)
    {
        var forum = FakeChannel.Create<IForumChannel>("help", OtherCategory, forumView);
        var other = FakeChannel.Create<IForumChannel>("jobs", OtherCategory, PermValue.Allow);

        var place = AuditLogService.DeletedThreadPlace(null, [7], [(other, [6UL]), (forum, [7UL, 8UL])]);

        Assert.Same(forum, place);
        Assert.Equal(expected, IsPublic(place));
    }

    [Fact]
    public void DeletedThread_Uncached_WithoutAMatchingForum_GetsNoCard()
    {
        var forum = FakeChannel.Create<IForumChannel>("help", OtherCategory, PermValue.Allow);

        Assert.Null(AuditLogService.DeletedThreadPlace(null, [], [(forum, [7UL])]));
        Assert.Null(AuditLogService.DeletedThreadPlace(null, [9], [(forum, [7UL])]));
    }

    [Fact]
    public void DeletedThread_Cached_DecidesForItself()
    {
        var thread = FakeChannel.Create<IThreadChannel>("a thread", Parent, threadType: ThreadType.PrivateThread);
        var forum = FakeChannel.Create<IForumChannel>("help", OtherCategory, PermValue.Allow);

        Assert.Same(thread, AuditLogService.DeletedThreadPlace(thread, [7], [(forum, [7UL])]));
    }

    private static bool IsPublic(IChannel? channel, IChannel? parent = null) =>
        LogChannels.IsPublicChannel(Complaints, channel, id => id == Parent ? parent : null);

    /// <summary>A Discord channel that only knows its name, category, thread type and who may view or connect to it.</summary>
    public class FakeChannel : DispatchProxy
    {
        private string _name = "";
        private ulong? _category;
        private ulong _id;
        private OverwritePermissions? _everyoneOverwrite;
        private ThreadType _threadType;
        private IGuild? _guild;

        public static T Create<T>(string name, ulong? category, PermValue? viewOverwrite = null, bool roleCanView = true,
            ThreadType threadType = ThreadType.PublicThread, ulong id = 0, PermValue? connectOverwrite = null,
            bool roleCanConnect = true) where T : class, IGuildChannel
        {
            var channel = Create<T, FakeChannel>();
            var fake = (FakeChannel)(object)channel;
            (fake._name, fake._category, fake._threadType, fake._id) = (name, category, threadType, id);
            fake._everyoneOverwrite = viewOverwrite == null && connectOverwrite == null
                ? null
                : new OverwritePermissions(viewChannel: viewOverwrite ?? PermValue.Inherit, connect: connectOverwrite ?? PermValue.Inherit);
            fake._guild = FakeGuild.With(FakeRole.With(new GuildPermissions(viewChannel: roleCanView, connect: roleCanConnect)));
            return channel;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_Id" => _id,
            "get_Name" => _name,
            "get_CategoryId" => _category,
            "get_Type" => _threadType,
            "get_Guild" => _guild,
            "GetPermissionOverwrite" when args?[0] is IRole => _everyoneOverwrite,
            _ => throw new NotSupportedException(method?.Name),
        };
    }

    public class FakeGuild : DispatchProxy
    {
        private IRole? _everyone;

        public static IGuild With(IRole everyone)
        {
            var guild = Create<IGuild, FakeGuild>();
            ((FakeGuild)(object)guild)._everyone = everyone;
            return guild;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method?.Name == "get_EveryoneRole" ? _everyone : throw new NotSupportedException(method?.Name);
    }

    public class FakeRole : DispatchProxy
    {
        private GuildPermissions _permissions;

        public static IRole With(GuildPermissions permissions)
        {
            var role = Create<IRole, FakeRole>();
            ((FakeRole)(object)role)._permissions = permissions;
            return role;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method?.Name == "get_Permissions" ? _permissions : throw new NotSupportedException(method?.Name);
    }

    #endregion
}
