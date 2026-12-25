using System.Globalization;
using System.IO;
using DiscordBot.Settings;

namespace DiscordBot.Services.Logging;

/// <summary>
/// The bot's log file (<c>log.txt</c>) and its backups (<c>log_backups/</c>). The file is moved to the backups when it
/// is a day old or too big, and <see cref="CleanUp"/> removes every entry before it gets older than
/// <see cref="LogRetentionSettings.Days"/>, whether or not the sweep of the log channels is on. The same clean-up removes
/// the copies of broken data files that have got that old.
/// </summary>
public sealed class LogFiles
{
    /// <summary>How often <see cref="CleanUp"/> has to run.</summary>
    public static readonly TimeSpan CleanUpInterval = TimeSpan.FromHours(1);

    // Entries go this much early, so that none gets too old before the next clean-up, even a late one.
    private static readonly TimeSpan CleanUpMargin = CleanUpInterval * 2;
    private static readonly TimeSpan MaxFileAge = TimeSpan.FromDays(1);
    internal const long MaxFileSize = 1024 * 1024 * 2; // 2MB
    private const string StampFormat = "d/M/yy HH:mm:ss";
    // As written by SerializeUtil.DeserializeFile: the file's name, then when the copy was made (UTC).
    private const string CorruptMarker = ".corrupt-";
    private const string CorruptStampFormat = "yyyyMMdd-HHmmss";

    private readonly string _rootPath;

    private readonly string _logPath;
    private readonly string _backupDirectory;
    private readonly string _oldXpLogPath;
    private readonly string _oldUserDataPath;
    private readonly TimeSpan _retention;
    private readonly TimeProvider _time;

    // One file operation at a time: a write must not land in a file that is being moved or rewritten.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime? _firstEntryAt;

    public LogFiles(BotSettings settings)
        : this(settings.ServerRootPath, TimeSpan.FromDays(settings.LogRetention.Days), TimeProvider.System)
    {
    }

    internal LogFiles(string rootPath, TimeSpan retention, TimeProvider time)
    {
        _rootPath = rootPath;
        _logPath = rootPath + "/log.txt";
        _backupDirectory = rootPath + "/log_backups/";
        _oldXpLogPath = rootPath + "/logXP.txt";
        _oldUserDataPath = rootPath + "/userdata.json";
        _retention = retention;
        _time = time;
        Directory.CreateDirectory(_backupDirectory);
    }

    /// <summary>The time as written at the start of every entry, in the local time zone.</summary>
    internal static string Stamp(DateTime time) => time.ToString(StampFormat, CultureInfo.InvariantCulture);

    /// <summary>Writes one entry (which may have several lines) to the log file.</summary>
    public async Task AppendAsync(string entry)
    {
        await _gate.WaitAsync();
        try
        {
            var now = _time.GetLocalNow().DateTime;
            BackUpIfDue(now);
            await File.AppendAllTextAsync(_logPath, $"[{Stamp(now)}] - {entry} {Environment.NewLine}");
            _firstEntryAt ??= now;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Removes the expired entries from the log file and the backups, deletes files that end up empty, deletes the
    /// XP log and member data file that earlier versions wrote, and the expired copies of broken data files. A file
    /// that can't be cleaned doesn't stop the others.
    /// </summary>
    public void CleanUp()
    {
        _gate.Wait();
        try
        {
            var now = _time.GetLocalNow().DateTime;
            var cutoff = now - _retention + CleanUpMargin;

            Try(_oldXpLogPath, File.Delete);
            Try(_oldUserDataPath, File.Delete);
            foreach (var path in Directory.GetFiles(_backupDirectory, "*.txt").Append(_logPath))
                Try(path, p => RemoveEntriesBefore(p, cutoff));
            DeleteCorruptCopiesBefore(_time.GetUtcNow().UtcDateTime - _retention + CleanUpMargin);

            _firstEntryAt = null;
            Try(_logPath, _ => BackUpIfDue(now));
        }
        finally
        {
            _gate.Release();
        }
    }

    private void DeleteCorruptCopiesBefore(DateTime cutoffUtc)
    {
        foreach (var path in Directory.GetFiles(_rootPath, $"*{CorruptMarker}*.bak"))
            Try(path, p =>
            {
                if (CopiedAt(p) < cutoffUtc)
                    File.Delete(p);
            });
    }

    // The name says when the copy was made; the file's own time is that of the data it was copied from.
    private static DateTime CopiedAt(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var stamp = name[(name.LastIndexOf(CorruptMarker, StringComparison.Ordinal) + CorruptMarker.Length)..];
        return DateTime.TryParseExact(stamp, CorruptStampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time
            : File.GetLastWriteTimeUtc(path);
    }

    private static void Try(string path, Action<string> action)
    {
        try { action(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LoggingService.LogToConsole($"[{nameof(LogFiles)}] Couldn't clean up {path}: {e.Message}", ExtendedLogSeverity.Warning);
        }
    }

    private void BackUpIfDue(DateTime now)
    {
        var file = new FileInfo(_logPath);
        if (!file.Exists || file.Length == 0)
        {
            _firstEntryAt = null;
            return;
        }

        var firstEntryAt = _firstEntryAt ??= File.ReadLines(_logPath).Select(EntryTime).FirstOrDefault(t => t != null) ?? file.LastWriteTime;
        if (file.Length <= MaxFileSize && now - firstEntryAt < MaxFileAge)
            return;

        var name = $"log_F{firstEntryAt:yyMMdd}_T{now:yyMMdd}";
        var backupPath = $"{_backupDirectory}{name}.txt";
        for (var i = 2; File.Exists(backupPath); i++)
            backupPath = $"{_backupDirectory}{name}_{i}.txt";
        File.Move(_logPath, backupPath);
        _firstEntryAt = null;
        LoggingService.LogToConsole($"[{nameof(LogFiles)}] Log file was backed up to {backupPath}", ExtendedLogSeverity.Info);
    }

    /// <summary>
    /// Entries are in time order, so a file whose first line is recent enough is left alone. Lines without a time belong
    /// to the entry above them; without one above them their age is unknown, and they go too.
    /// </summary>
    private static void RemoveEntriesBefore(string path, DateTime cutoff)
    {
        if (!File.Exists(path) || File.ReadLines(path).Select(EntryTime).FirstOrDefault() >= cutoff)
            return;

        var keep = false;
        var keptAny = false;
        var rewritten = path + ".tmp";
        using (var writer = new StreamWriter(rewritten, append: false))
        {
            foreach (var line in File.ReadLines(path))
            {
                if (EntryTime(line) is { } time)
                    keep = time >= cutoff;
                if (!keep)
                    continue;
                keptAny = true;
                writer.WriteLine(line);
            }
        }

        if (keptAny)
        {
            File.Move(rewritten, path, overwrite: true);
            return;
        }
        File.Delete(path);
        File.Delete(rewritten);
    }

    /// <summary>The time at the start of an entry, or null for a line that doesn't start one.</summary>
    private static DateTime? EntryTime(string line)
    {
        if (!line.StartsWith('[') || line.IndexOf(']') is not (> 0 and var end))
            return null;
        return DateTime.TryParseExact(line.AsSpan(1, end - 1), StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time
            : null;
    }
}
