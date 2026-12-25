using System.Reflection;
using Discord;
using DiscordBot.Services;
using DiscordBot.Services.Logging;

namespace DiscordBot.Tests.Services;

public sealed class LoggingServiceTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("udc-logging-");
    private readonly IMessageChannel _channel = DispatchProxy.Create<IMessageChannel, FakeChannel>();
    private readonly LoggingService _logging;

    public LoggingServiceTests()
    {
        // Never begun, so it takes no lines.
        var report = new StartupReport(null!, TimeSpan.Zero, TimeSpan.Zero, TimeProvider.System, TimeSpan.Zero, null!);
        _logging = new LoggingService(report, _ => _channel, new LogFiles(_folder.FullName, TimeSpan.FromDays(30), TimeProvider.System));
    }

    public void Dispose() => _folder.Delete(recursive: true);

    private FakeChannel Channel => (FakeChannel)(object)_channel;
    private string LogPath => Path.Combine(_folder.FullName, "log.txt");

    [Theory]
    [InlineData(Constants.MaxLengthChannelMessage - 1)]
    [InlineData(Constants.MaxLengthChannelMessage)]
    public async Task Log_PostsAMessageThatFits_AsItIs(int length)
    {
        var message = new string('a', length);

        await _logging.Log(LogBehaviour.ChannelAndFile, message);

        Assert.Equal(message, Assert.Single(Channel.Sent));
    }

    [Fact]
    public async Task Log_CutsALongerMessage_ForTheChannelOnly()
    {
        var message = new string('a', Constants.MaxLengthChannelMessage + 1);

        await _logging.Log(LogBehaviour.ChannelAndFile, message);

        var sent = Assert.Single(Channel.Sent);
        Assert.Equal(Constants.MaxLengthChannelMessage, sent.Length);
        Assert.EndsWith("… (cut)", sent);
        Assert.Contains(message, await File.ReadAllTextAsync(LogPath));
    }

    [Fact]
    public async Task Log_WhenTheChannelFails_StillWritesTheFile_AndDoesNotThrow()
    {
        Channel.Fails = true;

        await _logging.Log(LogBehaviour.ChannelAndFile, "the line");

        Assert.Single(Channel.Sent);
        Assert.Contains("the line", await File.ReadAllTextAsync(LogPath));
    }

    [Fact]
    public async Task Log_WhenTheFileFails_StillPosts_AndDoesNotThrow()
    {
        Directory.CreateDirectory(LogPath);

        await _logging.Log(LogBehaviour.ChannelAndFile, "the line");

        Assert.Equal("the line", Assert.Single(Channel.Sent));
    }

    /// <summary>A channel that only takes messages, and can refuse them.</summary>
    public class FakeChannel : DispatchProxy
    {
        public List<string> Sent { get; } = [];
        public bool Fails { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name != nameof(IMessageChannel.SendMessageAsync))
                throw new NotSupportedException(method?.Name);
            Sent.Add((string)args![0]!);
            return Fails
                ? Task.FromException<IUserMessage>(new InvalidOperationException("Discord says no"))
                : Task.FromResult<IUserMessage>(null!);
        }
    }
}
