using System.Diagnostics;
using Discord.Commands;
using Discord.Interactions;
using Discord.Net;
using Discord.WebSocket;
using DiscordBot.Settings;

namespace DiscordBot.Services.Logging;

#region Extended Log Severity

// We use DNets built in severity levels, but we add a few more for internal logging.
public enum ExtendedLogSeverity
{
    Critical = LogSeverity.Critical,
    Error = LogSeverity.Error,
    Warning = LogSeverity.Warning,
    Info = LogSeverity.Info,
    Verbose = LogSeverity.Verbose,
    Debug = LogSeverity.Debug,
    // Extended levels
    Positive = 10, // Positive(info) is green in the console
    LowWarning = 11, // LowWarning(warning) is yellow in the console
}

/// <summary>
/// An enum for specifying which logging behaviour to use. Can be combined with bitwise OR.
/// </summary>
/// <remarks>
/// When adding new behaviours, ensure that the value is a power of 2 (1, 2, 4, 8, 16, etc).
/// Do not add a "ALL" value, as this could be dangerous for future additions depending on how it's used.
/// If adding behaviours, maybe rename `LogAction` to avoid confusion unless there is no chance of ambiguity or conflict.
/// </remarks>
[Flags]
public enum LogBehaviour
{
    None = 0,
    Console = 1,
    Channel = 2,
    File = 4,
    // Common combinations
    ChannelAndFile = Channel | File,
    ConsoleChannelAndFile = Console | Channel | File,
}

public static class ExtendedLogSeverityExtensions
{
    public static ExtendedLogSeverity ToExtended(this LogSeverity severity)
    {
        return (ExtendedLogSeverity)severity;
    }

}

#endregion // Extended Log Severity

public class LoggingService : ILoggingService
{
    private const string ServiceName = "LoggingService";
    // Ends a channel message that didn't fit. The console and the log file have the rest.
    private const string CutMark = "… (cut)";

    private readonly Func<LogTopic, IMessageChannel?> _channel;
    private readonly StartupReport _startupReport;
    private readonly LogFiles _files;

    public LoggingService(BotSettings settings, StartupReport startupReport, LogChannels logChannels, LogFiles files)
        : this(startupReport, logChannels.Resolve, files)
    {
        if (settings.Channels.BotAnnouncement == null)
            LogToConsole($"[{ServiceName}] Error: Logging Channel not set in settings.json", LogSeverity.Error);
    }

    internal LoggingService(StartupReport startupReport, Func<LogTopic, IMessageChannel?> channel, LogFiles files)
    {
        _files = files;
        _channel = channel;
        _startupReport = startupReport;
    }

    public async Task Log(LogBehaviour behaviour, string message, ExtendedLogSeverity severity = ExtendedLogSeverity.Info, Embed? embed = null)
    {
        // The console and the file first: they don't depend on Discord.
        if (behaviour.HasFlag(LogBehaviour.Console))
            LogToConsole(message, severity);
        if (behaviour.HasFlag(LogBehaviour.File))
            await LogToFile(message, severity);
        if (behaviour.HasFlag(LogBehaviour.Channel))
            await LogToChannel(message, severity, embed);
    }

    public async Task LogToChannel(string message, ExtendedLogSeverity severity = ExtendedLogSeverity.Info, Embed? embed = null)
    {
        // A message Discord refuses must not break the command or the loop that logged it.
        try
        {
            if (_channel(LogTopic.General) is not { } logChannel)
                return;
            message = CutForChannel(message);
            // While starting, plain lines go into the startup report instead.
            if (embed == null && _startupReport.TryCapture(message, severity))
                return;
            await logChannel.SendMessageAsync(message, false, embed);
        }
        catch (Exception e)
        {
            LogToConsole($"[{ServiceName}] Couldn't post to the log channel: {Describe(e)}", ExtendedLogSeverity.Error);
        }
    }

    /// <summary>The message as it fits in a channel: a longer one is cut, and ends with a mark that shows it.</summary>
    private static string CutForChannel(string message)
    {
        if (message.Length <= Constants.MaxLengthChannelMessage)
            return message;
        var end = Constants.MaxLengthChannelMessage - CutMark.Length;
        // Not between the two halves of an emoji.
        if (char.IsHighSurrogate(message[end - 1]))
            end--;
        return message[..end] + CutMark;
    }

    public async Task<IUserMessage?> LogComponentsToChannel(MessageComponent components, IReadOnlyCollection<FileAttachment>? files = null, LogTopic topic = LogTopic.General)
    {
        if (_channel(topic) is not { } logChannel)
            return null;
        if (files is { Count: > 0 })
            return await logChannel.SendFilesAsync(files, components: components, flags: MessageFlags.ComponentsV2, allowedMentions: AllowedMentions.None);
        return await logChannel.SendMessageAsync(components: components, flags: MessageFlags.ComponentsV2, allowedMentions: AllowedMentions.None);
    }

    public async Task LogToFile(string message, ExtendedLogSeverity severity = ExtendedLogSeverity.Info)
    {
        try
        {
            await _files.AppendAsync($"[{severity}] - {message}");
        }
        catch (Exception e)
        {
            LogToConsole($"[{ServiceName}] Couldn't write to the log file: {e.Message}", ExtendedLogSeverity.Error);
        }
    }

    // Returns DateTime.Now in format: d/M/yy HH:mm:ss
    public static string ConsistentDateTimeFormat()
    {
        return LogFiles.Stamp(DateTime.Now);
    }

    // Logs DiscordNet specific messages, this shouldn't be used for normal logging
    public static Task DiscordNetLogger(LogMessage message)
    {
        LogToConsole($"{message.Source} | {DescribeDiscordNet(message)}", message.Severity.ToExtended());
        return Task.CompletedTask;
    }

    /// <summary>
    /// An error in an event handler, or in Discord.Net's handling of what Discord sent, is logged without its message,
    /// which can quote what a member typed. Its connection errors keep theirs: they say why the connection dropped.
    /// </summary>
    internal static string DescribeDiscordNet(LogMessage message)
    {
        if (message.Exception is not { } e)
            return message.Message;
        // Discord.Net's own words for those two.
        var canQuote = message.Message is { } text && (text.EndsWith("handler has thrown an unhandled exception.")
                                                       || text.StartsWith("Error handling "));
        return $"{message.Message} {(canQuote ? Describe(e) : e.ToString())}".TrimStart();
    }

    // Errors in ! commands, slash commands and other interactions.
    public static Task CommandLogger(LogMessage message)
    {
        LogToConsole($"{message.Source} | {DescribeWithoutMessage(message)}", message.Severity.ToExtended());
        return Task.CompletedTask;
    }

    /// <summary>The command that failed, and <see cref="Describe"/> of its error.</summary>
    internal static string DescribeWithoutMessage(LogMessage message) => message.Exception switch
    {
        null => message.Message,
        // Discord.Net's wrappers: they name the command, the error itself is inside. A CommandException's own message
        // also names the user.
        InteractionException { InnerException: { } inner } wrapper => $"{wrapper.CommandInfo} | {Describe(inner)}",
        CommandException { InnerException: { } inner } wrapper => $"{wrapper.Command.Name} | {Describe(inner)}",
        var e => Describe(e),
    };

    /// <summary>
    /// An exception's type and where it was thrown, then the same for the errors inside it. Without their messages, which
    /// can quote what a member typed. For an error from Discord, also the HTTP status and Discord's error code.
    /// </summary>
    internal static string Describe(Exception e)
    {
        var text = e.GetType().Name;
        if (e is HttpException http)
            text += $" (HTTP {(int)http.HttpCode}{(http.DiscordCode is { } code ? $", Discord error {(int)code}" : "")})";
        if (e.StackTrace is { } trace)
            text += $"\n{trace}";
        IEnumerable<Exception> inside = e is AggregateException many ? many.InnerExceptions
            : e.InnerException is { } one ? [one] : [];
        return text + string.Concat(inside.Select(i => $"\n---> {Describe(i)}"));
    }

    #region Console Messages
    public static void LogToConsole(string message, ExtendedLogSeverity severity = ExtendedLogSeverity.Info)
    {
        ConsoleColor restoreColour = Console.ForegroundColor;
        SetConsoleColour(severity);

        Console.WriteLine($"[{ConsistentDateTimeFormat()}] {message} [{severity}]");

        Console.ForegroundColor = restoreColour;
    }

    public static void LogToConsole(string message, LogSeverity severity) => LogToConsole(message, severity.ToExtended());

    public static void LogServiceDisabled(string service, string varName)
    {
        LogToConsole($"Service \"{service}\" is Disabled, {varName} is false in settings.json", ExtendedLogSeverity.LowWarning);
    }

    public static void LogServiceEnabled(string service)
    {
        LogToConsole($"Service \"{service}\" is Enabled", ExtendedLogSeverity.Info);
    }

    /// <summary>
    /// Same behaviour as LogToConsole, however this method is not included in the release build.
    /// Good if you need more verbose but obvious logging, but don't want it included in release.
    /// </summary>
    [Conditional("DEBUG")]
    public static void DebugLog(string message, ExtendedLogSeverity severity = ExtendedLogSeverity.Info)
    {
        LogToConsole(message, severity);
    }
    [Conditional("DEBUG")]
    public static void DebugLog(string message, LogSeverity severity) => DebugLog(message, severity.ToExtended());

    private static void SetConsoleColour(ExtendedLogSeverity severity)
    {
        switch (severity)
        {
            case ExtendedLogSeverity.Critical:
            case ExtendedLogSeverity.Error:
                Console.ForegroundColor = ConsoleColor.Red;
                break;
            case ExtendedLogSeverity.Warning:
                Console.ForegroundColor = ConsoleColor.Yellow;
                break;
            case ExtendedLogSeverity.Info:
                Console.ForegroundColor = ConsoleColor.White;
                break;
            case ExtendedLogSeverity.Positive:
                Console.ForegroundColor = ConsoleColor.Green;
                break;
            case ExtendedLogSeverity.LowWarning:
                Console.ForegroundColor = ConsoleColor.DarkYellow;
                break;
            // case ExtendedLogSeverity.Verbose:
            // case ExtendedLogSeverity.Debug:
            default:
                Console.ForegroundColor = ConsoleColor.DarkGray;
                break;
        }
    }
    #endregion
}

/// <summary>
/// Interface for the LoggingService, this is only really required if you want to use DI.
/// Logging to console and file is still available without this through the static methods.
/// </summary>
/// <remarks>
/// There is also DebugLog (LoggingService), which is only included in debug builds which is useful for more verbose logging during development.
/// </remarks>
public interface ILoggingService
{
    /// <summary>
    /// Standard logging, this will log to console, channel and file depending on the behaviour.
    /// </summary>
    /// <param name="behaviour">Where logs go, Console, Channel, File (Or some combination)</param>
    /// <param name="message">Message</param>
    /// <param name="severity">Info, Error, Warn, etc (Included in File and Console logging)</param>
    /// <param name="embed">Embed, only used by Channel Logging</param>
    Task Log(LogBehaviour behaviour, string message, ExtendedLogSeverity severity = ExtendedLogSeverity.Info, Embed? embed = null);

    /// <summary>
    /// Sends a Components V2 message to the log channel. Mentions never ping.
    /// Files are uploaded with the message so components can show them via <c>attachment://name</c>.
    /// Returns the sent message, or <c>null</c> when there is no log channel.
    /// </summary>
    /// <param name="topic">Picks the channel: the topic's own channel when configured, else the bot-announcement channel.</param>
    Task<IUserMessage?> LogComponentsToChannel(MessageComponent components, IReadOnlyCollection<FileAttachment>? files = null, LogTopic topic = LogTopic.General);

    /// <summary>
    /// 'Short hand' for logging to all CURRENT supported behaviours, console, channel and file.
    /// Same as calling `Log(LogBehaviour.ConsoleChannelAndFile, message, severity, embed);`
    /// </summary>
    Task LogAction(string message, ExtendedLogSeverity severity = ExtendedLogSeverity.Info, Embed? embed = null) =>
        Log(LogBehaviour.ConsoleChannelAndFile, message, severity, embed);

    /// <summary>
    /// 'Short hand' for logging to channel and file.
    /// Same as calling `Log(LogBehaviour.ChannelAndFile, message, severity, embed);`
    /// </summary>
    Task LogChannelAndFile(string message, ExtendedLogSeverity severity = ExtendedLogSeverity.Info, Embed? embed = null) =>
        Log(LogBehaviour.ChannelAndFile, message, severity, embed);
}