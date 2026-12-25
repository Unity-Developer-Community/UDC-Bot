using DiscordBot.Services.Utils;

namespace DiscordBot.Tests.Services;

public class AirportServiceTests
{
    [Theory]
    [InlineData(DayOfWeek.Sunday, 2)]
    [InlineData(DayOfWeek.Monday, 1)]
    [InlineData(DayOfWeek.Tuesday, 0)]
    [InlineData(DayOfWeek.Wednesday, 6)]
    [InlineData(DayOfWeek.Thursday, 5)]
    [InlineData(DayOfWeek.Friday, 4)]
    [InlineData(DayOfWeek.Saturday, 3)]
    public void DaysUntilTuesday_CountsForwards(DayOfWeek today, int expected) =>
        Assert.Equal(expected, AirportService.DaysUntilTuesday(today));

    [Fact]
    public void FlightTime_ShowsMinutes() =>
        Assert.Equal("05/01/27 09:45", AirportService.FlightTime(new DateTime(2027, 1, 5, 9, 45, 0)));
}
