using DiscordBot.Services.Utils.Weather;

namespace DiscordBot.Tests.Services;

public class WeatherQueryTests
{
    [Fact]
    public void WeatherQuery_EscapesTheCity()
    {
        var query = WeatherService.WeatherQuery("San José & co#1", "key", "metric");

        Assert.Equal(
            "https://api.openweathermap.org/data/2.5/weather?q=San%20Jos%C3%A9%20%26%20co%231&appid=key&units=metric", query);
    }
}
