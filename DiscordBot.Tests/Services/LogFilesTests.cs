using DiscordBot.Services.Logging;

namespace DiscordBot.Tests.Services;

public sealed class LogFilesTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 24, 12, 0, 0);

    private readonly string _root = Directory.CreateTempSubdirectory("udc-log-files-").FullName;
    private readonly FixedTime _time = new() { Now = new DateTimeOffset(Now, TimeSpan.Zero) };
    private readonly LogFiles _files;

    public LogFilesTests() => _files = new LogFiles(_root, TimeSpan.FromDays(30), _time);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string LogPath => Path.Combine(_root, "log.txt");
    private string BackupPath(string name) => Path.Combine(_root, "log_backups", name);
    private string[] Backups => Directory.GetFiles(Path.Combine(_root, "log_backups"));

    private static string Entry(DateTime at, string text) => $"[{at:d/M/yy HH:mm:ss}] - [Info] - {text} \n".Replace('.', '/');

    [Fact]
    public async Task Append_WritesStampedEntry()
    {
        await _files.AppendAsync("[Info] - hello");

        Assert.Equal($"[24/12/26 12:00:00] - [Info] - hello {Environment.NewLine}", File.ReadAllText(LogPath));
        Assert.Empty(Backups);
    }

    [Fact]
    public async Task Append_DayOldFile_MovesToBackups()
    {
        await _files.AppendAsync("first");
        _time.Now += TimeSpan.FromHours(23);
        await _files.AppendAsync("same file");
        _time.Now += TimeSpan.FromHours(1);
        await _files.AppendAsync("new file");

        var backup = Assert.Single(Backups);
        Assert.Equal("log_F261224_T261225.txt", Path.GetFileName(backup));
        Assert.Contains("same file", File.ReadAllText(backup));
        Assert.DoesNotContain("same file", File.ReadAllText(LogPath));
        Assert.Contains("new file", File.ReadAllText(LogPath));
    }

    [Fact]
    public async Task Append_BigFile_MovesToBackups_WithoutOverwritingOne()
    {
        for (var i = 0; i < 2; i++)
        {
            File.WriteAllText(LogPath, Entry(Now.AddHours(-1), new string('x', (int)LogFiles.MaxFileSize)));
            await _files.AppendAsync("next");
        }

        Assert.Equal(["log_F261224_T261224.txt", "log_F261224_T261224_2.txt"], Backups.Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Contains("next", File.ReadAllText(LogPath));
    }

    [Fact]
    public void CleanUp_RemovesExpiredEntries_WithTheirExtraLines()
    {
        // One long-lived file, as written by versions that only moved it at 2 MB.
        File.WriteAllText(LogPath,
            "a line without a time\n" + Entry(Now.AddDays(-90), "old") + "   at Old.StackTrace()\n" +
            Entry(Now.AddDays(-2), "recent") + "   at Recent.StackTrace()\n" + Entry(Now, "new"));

        _files.CleanUp();

        Assert.False(File.Exists(LogPath)); // Its first entry is two days old, so it is a backup now.
        var text = File.ReadAllText(Assert.Single(Backups));
        Assert.StartsWith("[22/12/26 12:00:00] - [Info] - recent", text);
        Assert.Contains("Recent.StackTrace", text);
        Assert.Contains("new", text);
        Assert.DoesNotContain("old", text);
        Assert.DoesNotContain("Old.StackTrace", text);
        Assert.DoesNotContain("without a time", text);
    }

    [Fact]
    public void CleanUp_Backups_ExpiredDeleted_MixedTrimmed_RecentUntouched()
    {
        File.WriteAllText(BackupPath("log_F1.txt"), Entry(Now.AddDays(-60), "a") + Entry(Now.AddDays(-31), "b"));
        File.WriteAllText(BackupPath("log_F2.txt"), Entry(Now.AddDays(-31), "expired") + Entry(Now.AddDays(-29), "kept"));
        var recent = Entry(Now.AddDays(-29), "c") + "extra line\n";
        File.WriteAllText(BackupPath("log_F3.txt"), recent);

        _files.CleanUp();

        Assert.Equal(["log_F2.txt", "log_F3.txt"], Backups.Select(Path.GetFileName).Order());
        Assert.DoesNotContain("expired", File.ReadAllText(BackupPath("log_F2.txt")));
        Assert.Contains("kept", File.ReadAllText(BackupPath("log_F2.txt")));
        Assert.Equal(recent, File.ReadAllText(BackupPath("log_F3.txt")));
    }

    [Fact]
    public async Task CleanUpEveryHour_NoEntryReachesTheRetentionPeriod()
    {
        for (var hour = 0; hour < 24 * 35; hour++)
        {
            await _files.AppendAsync($"hour {hour}");
            _files.CleanUp();
            _time.Now += LogFiles.CleanUpInterval;
        }

        var now = _time.Now.DateTime;
        var stamps = Backups.Append(LogPath).SelectMany(File.ReadLines)
            .Select(l => DateTime.ParseExact(l[1..l.IndexOf(']')], "d/M/yy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture))
            .ToList();
        Assert.True(now - stamps.Min() <= TimeSpan.FromDays(30));
        Assert.True(now - stamps.Min() > TimeSpan.FromDays(29));
    }

    [Fact]
    public void CleanUp_DeletesOldXpLog()
    {
        var xpLog = Path.Combine(_root, "logXP.txt");
        File.WriteAllText(xpLog, Entry(Now, "someone gained 5xp"));

        _files.CleanUp();

        Assert.False(File.Exists(xpLog));
    }

    [Fact]
    public void CleanUp_DeletesOldMemberDataFile()
    {
        var userData = Path.Combine(_root, "userdata.json");
        File.WriteAllText(userData, "{}");

        _files.CleanUp();

        Assert.False(File.Exists(userData));
    }

    [Fact]
    public void CleanUp_DeletesOldCopiesOfBrokenDataFiles()
    {
        string Copy(DateTime madeAt, string name = "userdata.json")
        {
            var path = Path.Combine(_root, $"{name}.corrupt-{madeAt:yyyyMMdd-HHmmss}.bak");
            File.WriteAllText(path, "{ broken");
            // Copying keeps the time of the data, which says nothing about the copy's age.
            File.SetLastWriteTimeUtc(path, Now.AddDays(-90));
            return path;
        }

        var old = Copy(Now.AddDays(-31));
        var recent = Copy(Now.AddDays(-29));
        var data = Path.Combine(_root, "botdata.json");
        File.WriteAllText(data, "{}");
        File.SetLastWriteTimeUtc(data, Now.AddDays(-90));

        _files.CleanUp();

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(data));
    }

    private sealed class FixedTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
