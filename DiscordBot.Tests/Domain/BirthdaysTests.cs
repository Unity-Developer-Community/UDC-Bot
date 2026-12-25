using DiscordBot.Domain;

namespace DiscordBot.Tests.Domain;

public class BirthdaysTests
{
    private static DateTime Date(int year, int month, int day) => new(year, month, day);

    [Theory]
    [InlineData("15/03/1990", 1990, 3, 15, true)]
    [InlineData("5/3/1990", 1990, 3, 5, true)]
    [InlineData("15/03", 1900, 3, 15, false)]
    [InlineData("29/02/2000", 2000, 2, 29, true)]
    [InlineData("29/02", 1904, 2, 29, false)]
    [InlineData("29/2", 1904, 2, 29, false)]
    [InlineData("28/02", 1900, 2, 28, false)]
    public void TryParse_ReadsBothFormats(string input, int year, int month, int day, bool hasYear)
    {
        Assert.True(Birthdays.TryParse(input, out var birthday));
        Assert.Equal(Date(year, month, day), birthday);
        Assert.Equal(DateTimeKind.Utc, birthday.Kind);
        Assert.Equal(hasYear, Birthdays.HasYear(birthday));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("15")]
    [InlineData("31/04")]
    [InlineData("30/02")]
    [InlineData("29/02/2001")]
    [InlineData("03/15")]
    [InlineData("15/03/90")]
    public void TryParse_RefusesOtherInput(string? input) => Assert.False(Birthdays.TryParse(input, out _));

    [Theory]
    [InlineData(1990, 3, 15, "March 15, 1990", "15 March 1990")]
    [InlineData(1900, 3, 15, "March 15", "15 March")]
    [InlineData(1904, 2, 29, "February 29", "29 February")]
    [InlineData(1904, 3, 15, "March 15, 1904", "15 March 1904")]
    public void Format_LeavesOutAYearThatWasNotGiven(int year, int month, int day, string monthFirst, string dayFirst)
    {
        Assert.Equal(monthFirst, Birthdays.Format(Date(year, month, day)));
        Assert.Equal(dayFirst, Birthdays.FormatDayFirst(Date(year, month, day)));
    }

    [Theory]
    [InlineData("2024-02-01", "2024-02-29")]
    [InlineData("2024-03-01", "2025-02-28")]
    [InlineData("2025-02-28", "2025-02-28")]
    [InlineData("2025-03-01", "2026-02-28")]
    [InlineData("2027-03-01", "2028-02-29")]
    public void Next_OfTheLeapDay_IsThe28thOutsideLeapYears(string today, string expected) =>
        Assert.Equal(DateTime.Parse(expected), Birthdays.Next(Date(1904, 2, 29), DateTime.Parse(today)));

    [Theory]
    [InlineData("2025-03-14", "2025-03-15")]
    [InlineData("2025-03-15", "2025-03-15")]
    [InlineData("2025-03-16", "2026-03-15")]
    public void Next_IncludesToday(string today, string expected) =>
        Assert.Equal(DateTime.Parse(expected), Birthdays.Next(Date(1990, 3, 15), DateTime.Parse(today)));

    [Theory]
    [InlineData("1990-03-15", "2025-03-14", 34)]
    [InlineData("1990-03-15", "2025-03-15", 35)]
    [InlineData("1990-03-15", "2025-03-16", 35)]
    [InlineData("2000-02-29", "2025-02-27", 24)]
    [InlineData("2000-02-29", "2025-02-28", 25)]
    [InlineData("2000-02-29", "2024-02-28", 23)]
    [InlineData("2000-02-29", "2024-02-29", 24)]
    public void Age_CountsFromTheBirthday(string birthday, string date, int expected) =>
        Assert.Equal(expected, Birthdays.Age(DateTime.Parse(birthday), DateTime.Parse(date)));

    [Theory]
    [InlineData("1900-03-15")]
    [InlineData("1904-02-29")]
    [InlineData("2025-03-15")]
    public void Age_IsUnknownWithoutAYear_OrInTheYearOfBirth(string birthday) =>
        Assert.Null(Birthdays.Age(DateTime.Parse(birthday), Date(2025, 6, 1)));
}
