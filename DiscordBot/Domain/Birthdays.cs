using System.Globalization;

namespace DiscordBot.Domain;

/// <summary>
/// A birthday as the database stores it: a date whose year the member may have left out. Without a year it is stored
/// in 1900, or in 1904 for 29 February, which 1900 doesn't have.
/// </summary>
public static class Birthdays
{
    private const int NoYear = 1900;
    private const int NoYearLeapDay = 1904;

    /// <summary>Reads <c>DD/MM/YYYY</c> or <c>DD/MM</c>.</summary>
    public static bool TryParse(string? input, out DateTime birthday)
    {
        birthday = default;
        if (string.IsNullOrWhiteSpace(input))
            return false;

        if (!TryParseDate(input, out var date))
        {
            // Without a year. It is read in a leap year, so that 29/02 is a date.
            if (!TryParseDate($"{input}/{NoYearLeapDay}", out date))
                return false;
            if (!IsLeapDay(date))
                date = new DateTime(NoYear, date.Month, date.Day);
        }

        // PostgreSQL writes want the kind set.
        birthday = DateTime.SpecifyKind(date, DateTimeKind.Utc);
        return true;
    }

    public static bool HasYear(DateTime birthday) =>
        birthday.Year != NoYear && !(birthday.Year == NoYearLeapDay && IsLeapDay(birthday));

    /// <summary>"March 15, 1990", or "March 15" without a year.</summary>
    public static string Format(DateTime birthday)
    {
        var text = birthday.ToString("MMMM dd", CultureInfo.InvariantCulture);
        return HasYear(birthday) ? $"{text}, {birthday.Year}" : text;
    }

    /// <summary>"15 March 1990", or "15 March" without a year.</summary>
    public static string FormatDayFirst(DateTime birthday) =>
        birthday.ToString(HasYear(birthday) ? "dd MMMM yyyy" : "dd MMMM", CultureInfo.InvariantCulture);

    /// <summary>The day the birthday counts on in <paramref name="year"/>: 29 February is the 28th outside leap years.</summary>
    public static DateTime InYear(DateTime birthday, int year) =>
        new(year, birthday.Month, Math.Min(birthday.Day, DateTime.DaysInMonth(year, birthday.Month)));

    /// <summary>The next day the birthday counts on, <paramref name="today"/> included.</summary>
    public static DateTime Next(DateTime birthday, DateTime today)
    {
        var next = InYear(birthday, today.Year);
        return next < today.Date ? InYear(birthday, today.Year + 1) : next;
    }

    /// <summary>The age on <paramref name="date"/>, or null without a year or in the year of birth.</summary>
    public static int? Age(DateTime birthday, DateTime date)
    {
        if (!HasYear(birthday) || birthday.Year == date.Year)
            return null;

        var age = date.Year - birthday.Year;
        return date.Date < InYear(birthday, date.Year) ? age - 1 : age;
    }

    private static bool IsLeapDay(DateTime date) => date is { Month: 2, Day: 29 };

    private static bool TryParseDate(string input, out DateTime date) =>
        DateTime.TryParseExact(input, "d/M/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}
