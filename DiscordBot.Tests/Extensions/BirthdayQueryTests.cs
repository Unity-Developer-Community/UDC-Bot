using System.Reflection;
using DiscordBot.Domain;
using DiscordBot.Extensions;
using DiscordBot.Tests.Services;
using Insight.Database;
using Npgsql;

namespace DiscordBot.Tests.Extensions;

/// <summary>Needs Docker. Runs the query for today's birthdays as if it were another day.</summary>
public class BirthdayQueryTests(CasinoDatabaseFixture db) : IClassFixture<CasinoDatabaseFixture>
{
    private static readonly (string UserID, string Birthday)[] Members =
    [
        ("leap", "29/02"),
        ("leapborn", "29/02/2000"),
        ("feb28", "28/02/1990"),
        ("march1", "01/03"),
    ];

    [Theory]
    [InlineData("2025-02-28", "feb28,leap,leapborn")]
    [InlineData("2025-03-01", "march1")]
    [InlineData("2024-02-28", "feb28")]
    [InlineData("2024-02-29", "leap,leapborn")]
    public async Task GetTodaysBirthdays_CountsTheLeapDayOnThe28thOutsideLeapYears(string today, string expected)
    {
        foreach (var (userId, text) in Members)
        {
            Assert.True(Birthdays.TryParse(text, out var birthday));
            await db.Database.Query!.InsertUser(new ServerUser { UserID = userId });
            await db.Database.Query!.UpdateBirthday(userId, birthday);
        }

        var sql = typeof(IServerUserRepo).GetMethod(nameof(IServerUserRepo.GetTodaysBirthdays))!
            .GetCustomAttribute<SqlAttribute>()!.Sql;
        await using var connection = new NpgsqlConnection(db.Settings.DbConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql.Replace("CURRENT_DATE", $"DATE '{today}'"), connection);
        await using var reader = await command.ExecuteReaderAsync();

        var found = new List<string>();
        while (await reader.ReadAsync())
            found.Add(reader.GetString(0));

        Assert.Equal(expected.Split(','), found.Order().ToArray());
    }
}
