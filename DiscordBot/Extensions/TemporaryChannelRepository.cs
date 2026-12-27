using Insight.Database;

namespace DiscordBot.Extensions;

/// <summary>A channel whose old messages, or a forum whose inactive posts, are deleted.</summary>
public class TemporaryChannel
{
    public string ChannelID { get; set; } = string.Empty;
    public int RetentionHours { get; set; }
    /// <summary>The bot's message saying that the channel is temporary. <c>0</c> for a forum, which has none.</summary>
    public string NoticeID { get; set; } = TemporaryChannelProps.NoNotice;
}

public static class TemporaryChannelProps
{
    public const string TableName = "temporary_channels";
    public const string ChannelID = nameof(TemporaryChannel.ChannelID);
    public const string RetentionHours = nameof(TemporaryChannel.RetentionHours);
    public const string NoticeID = nameof(TemporaryChannel.NoticeID);
    public const string NoNotice = "0";

    /// <summary>Runs at every start. Idempotent.</summary>
    public const string EnsureStatement =
        $"CREATE TABLE IF NOT EXISTS {TableName} ({ChannelID} varchar(32) PRIMARY KEY, {RetentionHours} integer NOT NULL, {NoticeID} varchar(32) NOT NULL)";
}

public interface ITemporaryChannelRepo
{
    [Sql($"SELECT * FROM {TemporaryChannelProps.TableName} ORDER BY {TemporaryChannelProps.ChannelID}")]
    Task<IList<TemporaryChannel>> GetAll();

    [Sql($"SELECT * FROM {TemporaryChannelProps.TableName} WHERE {TemporaryChannelProps.ChannelID} = @channelId")]
    Task<TemporaryChannel?> Get(string channelId);

    /// <summary>Adds the channel, or changes it when it is there already.</summary>
    [Sql($@"
    INSERT INTO {TemporaryChannelProps.TableName} ({TemporaryChannelProps.ChannelID}, {TemporaryChannelProps.RetentionHours}, {TemporaryChannelProps.NoticeID})
    VALUES (@channelId, @retentionHours, @noticeId)
    ON CONFLICT ({TemporaryChannelProps.ChannelID}) DO UPDATE SET
        {TemporaryChannelProps.RetentionHours} = EXCLUDED.{TemporaryChannelProps.RetentionHours},
        {TemporaryChannelProps.NoticeID} = EXCLUDED.{TemporaryChannelProps.NoticeID}")]
    Task Save(string channelId, int retentionHours, string noticeId);

    /// <summary>Returns the channel's ID, or null when it was removed or got another notice meanwhile.</summary>
    [Sql($@"
    UPDATE {TemporaryChannelProps.TableName} SET {TemporaryChannelProps.NoticeID} = @noticeId
    WHERE {TemporaryChannelProps.ChannelID} = @channelId AND {TemporaryChannelProps.NoticeID} = @oldNoticeId
    RETURNING {TemporaryChannelProps.ChannelID}")]
    Task<string?> ReplaceNotice(string channelId, string oldNoticeId, string noticeId);

    [Sql($"DELETE FROM {TemporaryChannelProps.TableName} WHERE {TemporaryChannelProps.ChannelID} = @channelId")]
    Task Remove(string channelId);
}
