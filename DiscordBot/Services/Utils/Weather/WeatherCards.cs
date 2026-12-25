namespace DiscordBot.Services.Utils.Weather;

/// <summary>The embeds of the weather commands, for both their text and slash versions.</summary>
public static class WeatherCards
{
    public const string NoResults = "API Returned no results.";

    private static readonly string[] AqiIndex = ["Invalid", "Good", "Fair", "Moderate", "Poor", "Very Poor"];

    public static EmbedBuilder Temperature(WeatherContainer.Result res, string replaceCityWith = "")
    {
        EmbedBuilder builder = new EmbedBuilder()
            .WithTitle($"{(replaceCityWith.Length == 0 ? res.name : replaceCityWith)} Temperature ({res.sys.country})")
            .WithDescription(
                $"Currently: **{Math.Round(res.main.Temp, 1)}°C** [Feels like **{Math.Round(res.main.Feels, 1)}°C**]")
            .WithColor(GetColour(res.main.Temp));

        return builder;
    }

    public static EmbedBuilder Weather(WeatherContainer.Result res, string replaceCityWith = "")
    {
        string extraInfo = string.Empty;

        DateTime sunrise = DateTime.UnixEpoch.AddSeconds(res.sys.sunrise)
            .AddSeconds(res.timezone);
        DateTime sunset = DateTime.UnixEpoch.AddSeconds(res.sys.sunset)
            .AddSeconds(res.timezone);

        // Sun rise/set
        if (res.sys.sunrise > 0)
            extraInfo += $"Sunrise **{sunrise:hh\\:mmtt}**, ";
        if (res.sys.sunset > 0)
            extraInfo += $"Sunset **{sunset:hh\\:mmtt}**\n";

        if (res.main.Temp > 0 && res.rain != null)
        {
            if (res.rain.Rain3h > 0)
                extraInfo += $"**{Math.Round(res.rain.Rain3h, 1)}mm** *of rain in the last 3 hours*\n";
            else if (res.rain.Rain1h > 0)
                extraInfo += $"**{Math.Round(res.rain.Rain1h, 1)}mm** *of rain in the last hour*\n";
        }
        else if (res.main.Temp <= 0 && res.snow != null)
        {
            if (res.snow.Snow3h > 0)
                extraInfo += $"**{Math.Round(res.snow.Snow3h, 1)}mm** *of snow in the last 3 hours*\n";
            else if (res.snow.Snow1h > 0)
                extraInfo += $"**{Math.Round(res.snow.Snow1h, 1)}mm** *of snow in the last hour*\n";
        }

        EmbedBuilder builder = new EmbedBuilder()
            .WithTitle($"{(replaceCityWith.Length == 0 ? res.name : replaceCityWith)} Weather ({res.sys.country}) [{DateTime.UtcNow.AddSeconds(res.timezone):hh\\:mmtt}]")
            .AddField(
                $"Weather: **{Math.Round(res.main.Temp, 1)}°C** [Feels like **{Math.Round(res.main.Feels, 1)}°C**]",
                $"{extraInfo}\n")
            .WithThumbnailUrl($"https://openweathermap.org/img/wn/{res.weather[0].Icon}@2x.png")
            .WithFooter(
                $"{res.clouds.all}% cloud cover with {GetWindDirection((float)res.wind.Deg)} {Math.Round((res.wind.Speed * 60f * 60f) / 1000f, 2)} km/h winds & {res.main.Humidity}% humidity.")
            .WithColor(GetColour(res.main.Temp));

        return builder;
    }

    public static EmbedBuilder Pollution(WeatherContainer.Result res, PollutionContainer.Result polResult, string replaceCityWith = "")
    {
        var comp = polResult.list[0].components;
        double combined = comp.CarbonMonoxide + comp.NitrogenMonoxide + comp.NitrogenDioxide + comp.Ozone +
                          comp.SulphurDioxide + comp.FineParticles + comp.CoarseParticulate + comp.Ammonia;

        List<(string, string)> visibleData = new List<(string, string)>()
        {
            ("CO", $"{((comp.CarbonMonoxide / combined) * 100f):F2}%"),
            ("NO", $"{((comp.NitrogenMonoxide / combined) * 100f):F2}%"),
            ("NO2", $"{((comp.NitrogenDioxide / combined) * 100f):F2}%"),
            ("O3", $"{((comp.Ozone / combined) * 100f):F2}%"),
            ("SO2", $"{((comp.SulphurDioxide / combined) * 100f):F2}%"),
            ("PM25", $"{((comp.FineParticles / combined) * 100f):F2}%"),
            ("PM10", $"{((comp.CoarseParticulate / combined) * 100f):F2}%"),
            ("NH3", $"{((comp.Ammonia / combined) * 100f):F2}%"),
        };

        var maxPercentLength = visibleData.Max(x => x.Item2.Length);
        var maxNameLength = visibleData.Max(x => x.Item1.Length);

        var desc = string.Empty;
        for (var i = 0; i < visibleData.Count; i++)
        {
            desc += $"`{visibleData[i].Item1.PadLeft(maxNameLength)} {visibleData[i].Item2.PadLeft(maxPercentLength, '\u2000')}`|";
            if (i == 3)
                desc += "\n";
        }

        EmbedBuilder builder = new EmbedBuilder()
            .WithTitle($"{(replaceCityWith.Length == 0 ? res.name : replaceCityWith)} Pollution ({res.sys.country})")
            .AddField($"Air Quality: **{AqiIndex[polResult.list[0].main.aqi]}** [Pollutants {combined:F2}μg/m3]\n", desc);

        return builder;
    }

    public static EmbedBuilder Time(WeatherContainer.Result res, string replaceCityWith = "")
    {
        var timezone = res.timezone / 3600;
        EmbedBuilder builder = new EmbedBuilder()
            .WithTitle($"{(replaceCityWith.Length == 0 ? res.name : replaceCityWith)} Time ({res.sys.country})")
            // Timestamp is UTC, so we need to add the timezone offset to get the local time in format "Sunday, June 04, 2023 7:01:09 AM"
            .WithDescription($"{DateTime.UtcNow.AddSeconds(res.timezone):dddd, MMMM dd, yyyy h:mm:ss tt}")
            .AddField("Timezone", $"UTC {(timezone > 0 ? "+" : "")}{timezone}:00");

        return builder;
    }

    /// <summary>
    /// Crude fixed colour to temp range.
    /// </summary>
    private static Color GetColour(float temp)
    {
        // We could lerp between values, but colour lerping is weird
        return temp switch
        {
            < -10f => new Color(161, 191, 255),
            < 0f => new Color(223, 231, 255),
            < 10f => new Color(243, 246, 255),
            < 20f => new Color(255, 245, 246),
            < 30f => new Color(255, 227, 212),
            < 40f => new Color(255, 186, 117),
            _ => new Color(255, 0, 0)
        };
    }

    private static string GetWindDirection(float windDeg)
    {
        if (windDeg < 22.5)
            return "N";
        if (windDeg < 67.5)
            return "NE";
        if (windDeg < 112.5)
            return "E";
        if (windDeg < 157.5)
            return "SE";
        if (windDeg < 202.5)
            return "S";
        if (windDeg < 247.5)
            return "SW";
        if (windDeg < 292.5)
            return "W";
        if (windDeg < 337.5)
            return "NW";
        return "N";
    }
}
