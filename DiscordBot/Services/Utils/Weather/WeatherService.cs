using Discord.WebSocket;
using DiscordBot.Settings;
using DiscordBot.Utils;

namespace DiscordBot.Services.Utils.Weather;

public class WeatherService
{
    private const string ServiceName = "FeedService";

    private readonly ILoggingService _loggingService;
    private readonly string _weatherApiKey;

    public WeatherService(ILoggingService loggingService, BotSettings settings)
    {
        _loggingService = loggingService;
        _weatherApiKey = settings.ApiKeys.Weather;

        if (string.IsNullOrWhiteSpace(_weatherApiKey))
        {
            _loggingService.LogAction($"[{ServiceName}] Error: Weather API Key is not set.", ExtendedLogSeverity.Warning);
        }
    }


    internal static string WeatherQuery(string city, string apiKey, string unit) =>
        $"https://api.openweathermap.org/data/2.5/weather?q={Uri.EscapeDataString(city)}&appid={apiKey}&units={unit}";

    public async Task<WeatherContainer.Result?> GetWeather(string city, string unit = "metric")
    {
        var query = WeatherQuery(city, _weatherApiKey, unit);
        return await SerializeUtil.LoadUrlDeserializeResult<WeatherContainer.Result>(query);
    }

    public async Task<PollutionContainer.Result?> GetPollution(double lon, double lat)
    {
        var query = $"https://api.openweathermap.org/data/2.5/air_pollution?lat={lat}&lon={lon}&appid={_weatherApiKey}";
        return await SerializeUtil.LoadUrlDeserializeResult<PollutionContainer.Result>(query);
    }

    /// <summary>The air quality card of the place <paramref name="res"/> is for, or null when there is no reading.</summary>
    public async Task<EmbedBuilder?> PollutionCard(WeatherContainer.Result res, string replaceCityWith = "")
    {
        var pollution = await GetPollution(Math.Round(res.coord.Lon, 4), Math.Round(res.coord.Lat, 4));
        return pollution is null ? null : WeatherCards.Pollution(res, pollution, replaceCityWith);
    }

    public async Task<(bool exists, WeatherContainer.Result? result)> CityExists(string city)
    {
        var res = await GetWeather(city: city);
        var exists = !object.Equals(res, default(WeatherContainer.Result));
        return (exists, res);
    }

}