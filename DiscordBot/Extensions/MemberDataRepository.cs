using DiscordBot.Domain;
using Insight.Database;

namespace DiscordBot.Extensions;

/// <summary>Someone the bot has data about who is no longer in the server.</summary>
public class MemberDeparture
{
    public string UserID { get; set; } = string.Empty;
    public DateTime LeftAt { get; set; }
}

/// <summary>What <see cref="IMemberDataRepo.EraseMember"/> removed, in rows.</summary>
public class ErasedRows
{
    public long Profiles { get; set; }
    public long CasinoAccounts { get; set; }
    public long Transactions { get; set; }
    public long Badges { get; set; }
    /// <summary>Other members' transactions that named this member and no longer do.</summary>
    public long NamedInTransactions { get; set; }
    /// <summary>Other members' badges that this member awarded and that no longer say so.</summary>
    public long NamedInBadges { get; set; }
}

/// <summary>Another member's transaction that names this member, without saying whose it is.</summary>
public class NamedInTransaction
{
    public DateTime CreatedAt { get; set; }
    public string TransactionType { get; set; } = string.Empty;
    public long Amount { get; set; }
}

/// <summary>A badge this member awarded, without saying to whom.</summary>
public class AwardedBadge
{
    public string BadgeTitle { get; set; } = string.Empty;
    public DateTime AwardedAt { get; set; }
}

public static class MemberDepartureProps
{
    public const string TableName = "member_departures";
    public const string UserID = nameof(MemberDeparture.UserID);
    public const string LeftAt = nameof(MemberDeparture.LeftAt);

    /// <summary>One row: the last user ID that was looked up while the member list wasn't available.</summary>
    public const string CursorTableName = "member_check_cursor";
    public const string CursorId = "id";
    public const string CursorRowId = "1";
    public const string LastUserID = "lastuserid";

    /// <summary>Runs at every start. Idempotent.</summary>
    public static readonly string[] EnsureStatements =
    [
        $"CREATE TABLE IF NOT EXISTS {TableName} ({UserID} varchar(32) PRIMARY KEY, {LeftAt} timestamptz NOT NULL)",
        $"CREATE TABLE IF NOT EXISTS {CursorTableName} ({CursorId} integer PRIMARY KEY, {LastUserID} varchar(32) NOT NULL)",
        $"INSERT INTO {CursorTableName} ({CursorId}, {LastUserID}) VALUES ({CursorRowId}, '0') ON CONFLICT ({CursorId}) DO NOTHING",
    ];
}

/// <summary>
/// Everything the database holds about one member, over all tables. A new table or column with a user ID belongs in
/// <see cref="EraseMember"/>, <see cref="StoredIds"/> and the export (<c>PrivacyService</c>).
/// </summary>
public interface IMemberDataRepo
{
    /// <summary>The member's ID as a whole number, not as a part of a longer one. A transaction's description is JSON, or plain text in old rows.</summary>
    private const string IdPattern = "('(?<![0-9])' || @userId || '(?![0-9])')";

    private const string NamesMember =
        $"{CasinoProps.TransactionUserID} <> @userId AND ({CasinoProps.TargetUserID} = @userId OR {CasinoProps.Details} ~ {IdPattern})";

    /// <summary>Who has data, including people who are only named in someone else's row. Also returns empty and null IDs.</summary>
    private const string StoredIds = $@"
        SELECT {UserProps.UserID} FROM {UserProps.TableName}
        UNION SELECT {CasinoProps.UserID} FROM {CasinoProps.CasinoTableName}
        UNION SELECT {CasinoProps.TransactionUserID} FROM {CasinoProps.TransactionTableName}
        UNION SELECT {CasinoProps.TargetUserID} FROM {CasinoProps.TransactionTableName}
        UNION SELECT COALESCE(
            substring({CasinoProps.Details} from '""to"":""([0-9]+)""'),
            substring({CasinoProps.Details} from '""from"":""([0-9]+)""'),
            substring({CasinoProps.Details} from '""admin"":""([0-9]+)""')) FROM {CasinoProps.TransactionTableName}
        UNION SELECT {UserBadgeProps.UserID} FROM {UserBadgeProps.TableName}
        UNION SELECT {UserBadgeProps.AwardedBy} FROM {UserBadgeProps.TableName}";

    /// <summary>
    /// Deletes the member's own rows and blanks their ID in the rows of others, whose history keeps its amounts and dates.
    /// One statement, so it happens completely or not at all. Can't be undone.
    /// </summary>
    [Sql($@"
    WITH profiles AS (
        DELETE FROM {UserProps.TableName} WHERE {UserProps.UserID} = @userId RETURNING 1),
    casino_accounts AS (
        DELETE FROM {CasinoProps.CasinoTableName} WHERE {CasinoProps.UserID} = @userId RETURNING 1),
    transactions AS (
        DELETE FROM {CasinoProps.TransactionTableName} WHERE {CasinoProps.TransactionUserID} = @userId RETURNING 1),
    badges AS (
        DELETE FROM {UserBadgeProps.TableName} WHERE {UserBadgeProps.UserID} = @userId RETURNING 1),
    departures AS (
        DELETE FROM {MemberDepartureProps.TableName} WHERE {MemberDepartureProps.UserID} = @userId),
    named_in_transactions AS (
        UPDATE {CasinoProps.TransactionTableName}
        SET {CasinoProps.TargetUserID} = NULLIF({CasinoProps.TargetUserID}, @userId),
            {CasinoProps.Details} = regexp_replace({CasinoProps.Details}, {IdPattern}, '', 'g')
        WHERE {NamesMember}
        RETURNING 1),
    named_in_badges AS (
        UPDATE {UserBadgeProps.TableName} SET {UserBadgeProps.AwardedBy} = ''
        WHERE {UserBadgeProps.AwardedBy} = @userId AND {UserBadgeProps.UserID} <> @userId
        RETURNING 1)
    SELECT
        (SELECT COUNT(*) FROM profiles) AS {nameof(ErasedRows.Profiles)},
        (SELECT COUNT(*) FROM casino_accounts) AS {nameof(ErasedRows.CasinoAccounts)},
        (SELECT COUNT(*) FROM transactions) AS {nameof(ErasedRows.Transactions)},
        (SELECT COUNT(*) FROM badges) AS {nameof(ErasedRows.Badges)},
        (SELECT COUNT(*) FROM named_in_transactions) AS {nameof(ErasedRows.NamedInTransactions)},
        (SELECT COUNT(*) FROM named_in_badges) AS {nameof(ErasedRows.NamedInBadges)}")]
    Task<ErasedRows> EraseMember(string userId);

    #region Export

    [Sql($"SELECT * FROM {CasinoProps.TransactionTableName} WHERE {CasinoProps.TransactionUserID} = @userId ORDER BY {CasinoProps.TransactionCreatedAt}")]
    Task<IList<TokenTransaction>> GetAllTransactions(string userId);

    [Sql($@"
    SELECT {CasinoProps.TransactionCreatedAt}, {CasinoProps.TransactionType}, {CasinoProps.Amount}
    FROM {CasinoProps.TransactionTableName} WHERE {NamesMember} ORDER BY {CasinoProps.TransactionCreatedAt}")]
    Task<IList<NamedInTransaction>> GetTransactionsNaming(string userId);

    [Sql($@"
    SELECT b.{BadgeProps.Title} AS {nameof(AwardedBadge.BadgeTitle)}, ub.{UserBadgeProps.AwardedAt}
    FROM {UserBadgeProps.TableName} ub
    JOIN {BadgeProps.TableName} b ON ub.{UserBadgeProps.BadgeId} = b.{BadgeProps.Id}
    WHERE ub.{UserBadgeProps.AwardedBy} = @userId AND ub.{UserBadgeProps.UserID} <> @userId
    ORDER BY ub.{UserBadgeProps.AwardedAt}")]
    Task<IList<AwardedBadge>> GetBadgesAwardedBy(string userId);

    #endregion

    #region Departures

    [Sql(StoredIds)]
    Task<IList<string?>> GetStoredIds();

    [Sql($"SELECT * FROM {MemberDepartureProps.TableName}")]
    Task<IList<MemberDeparture>> GetDepartures();

    /// <summary>
    /// Records that someone left at <paramref name="leftAt"/>, over an earlier date. Does nothing when the bot has no data
    /// about them, unless <paramref name="storedElsewhere"/>: they have data outside the database.
    /// </summary>
    [Sql($@"
    INSERT INTO {MemberDepartureProps.TableName} ({MemberDepartureProps.UserID}, {MemberDepartureProps.LeftAt})
    SELECT @userId, @leftAt
    WHERE @storedElsewhere OR EXISTS (SELECT 1 FROM ({StoredIds}) AS stored WHERE stored.{UserProps.UserID} = @userId)
    ON CONFLICT ({MemberDepartureProps.UserID}) DO UPDATE SET {MemberDepartureProps.LeftAt} = EXCLUDED.{MemberDepartureProps.LeftAt}")]
    Task RecordDeparture(string userId, DateTime leftAt, bool storedElsewhere);

    /// <summary>Marks people found missing, keeping an earlier date. <paramref name="userIds"/> is a comma-separated list.</summary>
    [Sql($@"
    INSERT INTO {MemberDepartureProps.TableName} ({MemberDepartureProps.UserID}, {MemberDepartureProps.LeftAt})
    SELECT missing, @leftAt FROM unnest(string_to_array(@userIds, ',')) AS missing
    ON CONFLICT ({MemberDepartureProps.UserID}) DO NOTHING")]
    Task MarkMissing(string userIds, DateTime leftAt);

    /// <summary>For people who are back. <paramref name="userIds"/> is a comma-separated list.</summary>
    [Sql($"DELETE FROM {MemberDepartureProps.TableName} WHERE {MemberDepartureProps.UserID} = ANY(string_to_array(@userIds, ','))")]
    Task ClearDepartures(string userIds);

    [Sql($"SELECT {MemberDepartureProps.LastUserID} FROM {MemberDepartureProps.CursorTableName} WHERE {MemberDepartureProps.CursorId} = {MemberDepartureProps.CursorRowId}")]
    Task<string?> GetLastCheckedId();

    [Sql($"UPDATE {MemberDepartureProps.CursorTableName} SET {MemberDepartureProps.LastUserID} = @userId WHERE {MemberDepartureProps.CursorId} = {MemberDepartureProps.CursorRowId}")]
    Task SetLastCheckedId(string userId);

    #endregion
}
