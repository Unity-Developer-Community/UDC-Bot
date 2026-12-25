using System.Net;
using System.Reflection;
using Discord;
using Discord.Commands;
using Discord.Interactions;
using Discord.Net;
using Discord.WebSocket;
using DiscordBot.Services.Logging;

namespace DiscordBot.Tests.Services;

public class InteractionLogTests
{
    [Fact]
    public void DescribeWithoutMessage_GivesTypeAndPlace_NotTheMessage()
    {
        Exception exception;
        try { throw new InvalidOperationException("what the member typed"); }
        catch (Exception e) { exception = e; }

        // Discord.Net logs a command's error inside an InteractionException that was never thrown itself.
        var logged = new InteractionException(null, null, exception);

        var text = LoggingService.DescribeWithoutMessage(new LogMessage(LogSeverity.Error, "App Commands", null, logged));

        Assert.Contains(nameof(InvalidOperationException), text);
        Assert.Contains(nameof(DescribeWithoutMessage_GivesTypeAndPlace_NotTheMessage), text);
        Assert.DoesNotContain("what the member typed", text);
    }

    [Fact]
    public async Task DescribeWithoutMessage_ForATextCommand_NamesTheCommandNotTheUser()
    {
        var module = await new CommandService().CreateModuleAsync("", builder =>
            builder.AddCommand("echo", (_, _, _, _) => Task.CompletedTask, _ => { }));
        var context = ContextFake.Create<ICommandContext>(new()
        {
            ["get_User"] = DispatchProxy.Create<IUser, NamedUser>(),
            ["get_Guild"] = null,
            ["get_Channel"] = null,
        });
        Exception exception;
        try { throw new InvalidOperationException("what the member typed"); }
        catch (Exception e) { exception = e; }

        var logged = new CommandException(module.Commands[0], context, exception);
        Assert.Contains(NamedUser.Name, logged.Message);

        var text = LoggingService.DescribeWithoutMessage(new LogMessage(LogSeverity.Error, "Command", null, logged));

        Assert.StartsWith($"echo | {nameof(InvalidOperationException)}", text);
        Assert.Contains(nameof(DescribeWithoutMessage_ForATextCommand_NamesTheCommandNotTheUser), text);
        Assert.DoesNotContain("what the member typed", text);
        Assert.DoesNotContain(NamedUser.Name, text);
    }

    private const string Typed = "what the member typed";

    private static Exception Thrown(Exception exception)
    {
        try { throw exception; }
        catch (Exception e) { return e; }
    }

    [Fact]
    public void Describe_APlainException_GivesTypeAndPlace_AlsoOfTheOneInside()
    {
        var text = LoggingService.Describe(Thrown(new InvalidOperationException(Typed, Thrown(new FormatException(Typed)))));

        Assert.StartsWith(nameof(InvalidOperationException), text);
        Assert.Contains($"---> {nameof(FormatException)}", text);
        Assert.Contains(nameof(Thrown), text);
        Assert.DoesNotContain(Typed, text);
    }

    [Fact]
    public void Describe_AnAggregate_GivesEveryErrorInside()
    {
        var text = LoggingService.Describe(new AggregateException(Typed,
            Thrown(new InvalidOperationException(Typed)), Thrown(new FormatException(Typed))));

        Assert.Contains(nameof(InvalidOperationException), text);
        Assert.Contains(nameof(FormatException), text);
        Assert.Contains(nameof(Thrown), text);
        Assert.DoesNotContain(Typed, text);
    }

    [Fact]
    public void Describe_AnHttpException_GivesStatusAndDiscordCode()
    {
        var refused = Thrown(new HttpException(HttpStatusCode.Forbidden, null, (DiscordErrorCode)50013, Typed));
        Assert.Contains(Typed, refused.Message);

        var text = LoggingService.Describe(refused);

        Assert.StartsWith($"{nameof(HttpException)} (HTTP 403, Discord error 50013)", text);
        Assert.Contains(nameof(Thrown), text);
        Assert.DoesNotContain(Typed, text);
    }

    // With Discord.Net's own wording, which is what tells a handler's error from a connection error.
    [Fact]
    public async Task DescribeDiscordNet_ForAnErrorInAnEventHandler_LeavesOutTheMessage()
    {
        await using var client = new DiscordSocketClient();
        var logged = new TaskCompletionSource<LogMessage>();
        client.Log += message =>
        {
            logged.TrySetResult(message);
            return Task.CompletedTask;
        };
        Func<Task> handler = () => throw new InvalidOperationException(Typed);
        var invoke = typeof(DiscordSocketClient).GetMethod("TimeoutWrap", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await (Task)invoke.Invoke(client, ["MessageReceived", handler])!;

        var text = LoggingService.DescribeDiscordNet(await logged.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Contains("MessageReceived", text);
        Assert.Contains(nameof(InvalidOperationException), text);
        Assert.DoesNotContain(Typed, text);
    }

    [Fact]
    public void DescribeDiscordNet_KeepsTheMessageOfAConnectionError()
    {
        var closed = new Exception("WebSocket connection was closed", new WebSocketClosedException(1001, "going away"));

        var text = LoggingService.DescribeDiscordNet(new LogMessage(LogSeverity.Warning, "Gateway", null, closed));

        Assert.Contains("WebSocket connection was closed", text);
        Assert.Contains("going away", text);
    }

    public class ContextFake : DispatchProxy
    {
        private Dictionary<string, object?> _values = [];

        public static T Create<T>(Dictionary<string, object?> values) where T : class
        {
            var fake = Create<T, ContextFake>();
            ((ContextFake)(object)fake)._values = values;
            return fake;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            _values.TryGetValue(method!.Name, out var value) ? value : throw new NotSupportedException(method.Name);
    }

    public class NamedUser : DispatchProxy
    {
        public const string Name = "SomeMember";

        public override string ToString() => Name;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => throw new NotSupportedException(method!.Name);
    }
}
