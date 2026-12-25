using Insight.Database;

namespace DiscordBot.Extensions;

public class ServerUser
{
    // ReSharper disable once InconsistentNaming
    public string UserID { get; set; } = string.Empty;
    public int Karma { get; set; }
    public int KarmaWeekly { get; set; }
    public int KarmaMonthly { get; set; }
    public int KarmaYearly { get; set; }
    public int KarmaGiven { get; set; }
    public long Exp { get; set; }
    public int Level { get; set; }
    // DefaultCity - Optional Location for Weather, BDay, Temp, Time, etc. (Added - Jan 2024)
    public string DefaultCity { get; set; } = string.Empty;
    // Birthday - Optional birthday for user (Added for database birthday feature)
    public DateTime? Birthday { get; set; }
}

/// <summary>
/// Table Properties for ServerUser. Intended to be used with IServerUserRepo and enforce consistency and reduce errors.
/// </summary>
public static class UserProps
{
    public const string TableName = "users";

    public const string UserID = nameof(ServerUser.UserID);
    public const string Karma = nameof(ServerUser.Karma);
    public const string KarmaWeekly = nameof(ServerUser.KarmaWeekly);
    public const string KarmaMonthly = nameof(ServerUser.KarmaMonthly);
    public const string KarmaYearly = nameof(ServerUser.KarmaYearly);
    public const string KarmaGiven = nameof(ServerUser.KarmaGiven);
    public const string Exp = nameof(ServerUser.Exp);
    public const string Level = nameof(ServerUser.Level);
    public const string DefaultCity = nameof(ServerUser.DefaultCity);
    public const string Birthday = nameof(ServerUser.Birthday);
}

/// <summary>
/// A member gets their row on first activity, not when they join. A write that can come first must be an upsert: a plain
/// UPDATE of a missing row changes nothing and reports nothing.
/// </summary>
public interface IServerUserRepo
{
    /// <summary>Returns the existing row when there already is one, so two first activities at once both succeed.</summary>
    [Sql($@"
    INSERT INTO {UserProps.TableName} ({UserProps.UserID}) VALUES (@{UserProps.UserID})
    ON CONFLICT ({UserProps.UserID}) DO UPDATE SET {UserProps.UserID} = EXCLUDED.{UserProps.UserID}
    RETURNING *")]
    Task<ServerUser> InsertUser(ServerUser user);

    [Sql($"SELECT * FROM {UserProps.TableName} WHERE {UserProps.UserID} = @userId")]
    Task<ServerUser> GetUser(string userId);

    #region Ranks

    [Sql($"SELECT {UserProps.UserID}, {UserProps.Karma}, {UserProps.Level}, {UserProps.Exp} FROM {UserProps.TableName} ORDER BY {UserProps.Level} DESC, RANDOM() LIMIT @n")]
    Task<IList<ServerUser>> GetTopLevel(int n);
    [Sql($"SELECT {UserProps.UserID}, {UserProps.Karma}, {UserProps.KarmaGiven} FROM {UserProps.TableName} ORDER BY {UserProps.Karma} DESC, RANDOM() LIMIT @n")]
    Task<IList<ServerUser>> GetTopKarma(int n);
    [Sql($"SELECT {UserProps.UserID}, {UserProps.KarmaWeekly} FROM {UserProps.TableName} ORDER BY {UserProps.KarmaWeekly} DESC, RANDOM() LIMIT @n")]
    Task<IList<ServerUser>> GetTopKarmaWeekly(int n);
    [Sql($"SELECT {UserProps.UserID}, {UserProps.KarmaMonthly} FROM {UserProps.TableName} ORDER BY {UserProps.KarmaMonthly} DESC, RANDOM() LIMIT @n")]
    Task<IList<ServerUser>> GetTopKarmaMonthly(int n);
    [Sql($"SELECT {UserProps.UserID}, {UserProps.KarmaYearly} FROM {UserProps.TableName} ORDER BY {UserProps.KarmaYearly} DESC, RANDOM() LIMIT @n")]
    Task<IList<ServerUser>> GetTopKarmaYearly(int n);
    [Sql($"SELECT COUNT({UserProps.UserID})+1 FROM {UserProps.TableName} WHERE {UserProps.Level} > @level")]
    Task<long> GetLevelRank(string userId, int level);
    [Sql($"SELECT COUNT({UserProps.UserID})+1 FROM {UserProps.TableName} WHERE {UserProps.Karma} > @karma")]
    Task<long> GetKarmaRank(string userId, int karma);

    #endregion // Ranks

    #region Update Values

    [Sql($@"
    INSERT INTO {UserProps.TableName} AS u ({UserProps.UserID}, {UserProps.Karma}, {UserProps.KarmaWeekly}, {UserProps.KarmaMonthly}, {UserProps.KarmaYearly})
    VALUES (@userId, 1, 1, 1, 1)
    ON CONFLICT ({UserProps.UserID}) DO UPDATE SET
        {UserProps.Karma} = u.{UserProps.Karma} + 1, {UserProps.KarmaWeekly} = u.{UserProps.KarmaWeekly} + 1,
        {UserProps.KarmaMonthly} = u.{UserProps.KarmaMonthly} + 1, {UserProps.KarmaYearly} = u.{UserProps.KarmaYearly} + 1")]
    Task IncrementKarma(string userId);
    [Sql($@"
    INSERT INTO {UserProps.TableName} AS u ({UserProps.UserID}, {UserProps.KarmaGiven}) VALUES (@userId, 1)
    ON CONFLICT ({UserProps.UserID}) DO UPDATE SET {UserProps.KarmaGiven} = u.{UserProps.KarmaGiven} + 1")]
    Task IncrementKarmaGiven(string userId);
    [Sql($"UPDATE {UserProps.TableName} SET {UserProps.Exp} = @xp WHERE {UserProps.UserID} = @userId")]
    Task UpdateXp(string userId, long xp);
    [Sql($"UPDATE {UserProps.TableName} SET {UserProps.Level} = @level WHERE {UserProps.UserID} = @userId")]
    Task UpdateLevel(string userId, int level);
    [Sql($@"
    INSERT INTO {UserProps.TableName} ({UserProps.UserID}, {UserProps.DefaultCity}) VALUES (@userId, @city)
    ON CONFLICT ({UserProps.UserID}) DO UPDATE SET {UserProps.DefaultCity} = EXCLUDED.{UserProps.DefaultCity}")]
    Task UpdateDefaultCity(string userId, string? city);
    [Sql($"UPDATE {UserProps.TableName} SET {UserProps.Birthday} = @birthday WHERE {UserProps.UserID} = @userId")]
    Task UpdateBirthday(string userId, DateTime? birthday);

    #endregion // Update Values

    #region Get Single Values

    [Sql($"SELECT {UserProps.Karma} FROM {UserProps.TableName} WHERE {UserProps.UserID} = @userId")]
    Task<int> GetKarma(string userId);
    [Sql($"SELECT {UserProps.KarmaGiven} FROM {UserProps.TableName} WHERE {UserProps.UserID} = @userId")]
    Task<int> GetKarmaGiven(string userId);
    [Sql($"SELECT {UserProps.Exp} FROM {UserProps.TableName} WHERE {UserProps.UserID} = @userId")]
    Task<long> GetXp(string userId);
    [Sql($"SELECT {UserProps.Level} FROM {UserProps.TableName} WHERE {UserProps.UserID} = @userId")]
    Task<int> GetLevel(string userId);
    [Sql($"SELECT {UserProps.DefaultCity} FROM {UserProps.TableName} WHERE {UserProps.UserID} = @userId")]
    Task<string> GetDefaultCity(string userId);
    [Sql($"SELECT {UserProps.Birthday} FROM {UserProps.TableName} WHERE {UserProps.UserID} = @userId")]
    Task<DateTime?> GetBirthday(string userId);

    #endregion // Get Single Values

    #region Birthday Queries

    /// <summary>
    /// Get all users whose birthday is today (ignoring year). Outside leap years, those born on 29 February count on
    /// the 28th, as in <c>Birthdays.InYear</c>.
    /// </summary>
    [Sql($@"
    SELECT {UserProps.UserID}, {UserProps.Birthday}
    FROM {UserProps.TableName}
    WHERE (EXTRACT(MONTH FROM {UserProps.Birthday}) = EXTRACT(MONTH FROM CURRENT_DATE)
            AND EXTRACT(DAY FROM {UserProps.Birthday}) = EXTRACT(DAY FROM CURRENT_DATE))
        OR (EXTRACT(MONTH FROM {UserProps.Birthday}) = 2 AND EXTRACT(DAY FROM {UserProps.Birthday}) = 29
            AND EXTRACT(MONTH FROM CURRENT_DATE) = 2 AND EXTRACT(DAY FROM CURRENT_DATE) = 28
            AND EXTRACT(DAY FROM CURRENT_DATE + 1) = 1)")]
    Task<IList<ServerUser>> GetTodaysBirthdays();

    /// <summary>Get all users with a defined birthday, sorted by month/day.</summary>
    [Sql($@"
    SELECT {UserProps.UserID}, {UserProps.Birthday}
    FROM {UserProps.TableName}
    WHERE {UserProps.Birthday} IS NOT NULL
    ORDER BY EXTRACT(MONTH FROM {UserProps.Birthday}), EXTRACT(DAY FROM {UserProps.Birthday}), {UserProps.UserID}")]
    Task<IList<ServerUser>> GetAllBirthdays();

    #endregion // Birthday Queries

    /// <summary>Returns a count of {Props.TableName} in the Table, otherwise it fails. </summary>
    [Sql($"SELECT COUNT(*) FROM {UserProps.TableName}")]
    Task<long> TestConnection();
}