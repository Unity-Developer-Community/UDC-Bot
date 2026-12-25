using Discord.Commands;
using DiscordBot.Attributes;
using DiscordBot.Services;
using DiscordBot.Services.Moderation;
using Newtonsoft.Json;

namespace DiscordBot.Modules.Utils.Weather;
// https://openweathermap.org/current#call

// Allows UserModule !help to show commands from this module
[Group("UserModule"), Alias("")]
public class WeatherModule : ModuleBase
{
    public BotDeletionRegistry BotDeletions { get; set; } = null!;
    #region Dependency Injection

    public WeatherService WeatherService { get; set; } = null!;
    public UserExtendedService UserExtendedService { get; set; } = null!;

    #endregion

    [Command("WeatherHelp")]
    [Summary("How to use the weather module.")]
    [Priority(100)]
    public async Task WeatherHelp()
    {
        EmbedBuilder builder = new EmbedBuilder()
            .WithTitle("Weather Module Help")
            .WithDescription(
                "If the city isn't correct you will need to include the correct [city codes](https://www.iso.org/obp/ui/#search).\n**Example Usage**: *!Weather Wellington, UK*");
        await Context.Message.DeleteCommandMessageAsync(BotDeletions);
        await ReplyAsync(embed: builder.Build()).DeleteAfterSeconds(seconds: 30)!;
    }

    #region Temperature

    private async Task<EmbedBuilder?> TemperatureEmbed(string city, string replaceCityWith = "")
    {
        WeatherContainer.Result? res = await WeatherService.GetWeather(city: city);
        if (!await IsResultsValid(res) || res is null)
            return null;

        return WeatherCards.Temperature(res, replaceCityWith);
    }

    [Command("Temperature"), HideFromHelp]
    [Summary("Attempts to provide the temperature of the user provided.")]
    [Alias("temp"), Priority(20)]
    public async Task Temperature(IUser? user = null)
    {
        user ??= Context.User;
        if (!await DoesUserHaveDefaultCity(user))
            return;

        var city = await UserExtendedService.GetUserDefaultCity(user);
        var builder = await TemperatureEmbed(city, user.GetUserPreferredName());
        if (builder == null)
            return;
        builder.FooterRequestedBy(Context.User);

        await ReplyAsync(embed: builder.Build());
    }

    [Command("Temperature")]
    [Summary("Attempts to provide the temperature of the city provided.")]
    [Alias("temp"), Priority(20)]
    public async Task Temperature(params string[] city)
    {
        var builder = await TemperatureEmbed(string.Join(" ", city));
        if (builder == null)
            return;

        await ReplyAsync(embed: builder.Build());
    }

    #endregion // Temperature

    #region Weather

    private async Task<EmbedBuilder?> WeatherEmbed(string city, string replaceCityWith = "")
    {
        WeatherContainer.Result? res = await WeatherService.GetWeather(city: city);
        if (!await IsResultsValid(res) || res is null)
            return null;

        return WeatherCards.Weather(res, replaceCityWith);
    }

    [Command("Weather"), HideFromHelp, Priority(20)]
    [Summary("Attempts to provide the weather of the user provided.")]
    public async Task CurentWeather(IUser? user = null)
    {
        user ??= Context.User;
        if (!await DoesUserHaveDefaultCity(user))
            return;

        var city = await UserExtendedService.GetUserDefaultCity(user);
        var builder = await WeatherEmbed(city, user.GetUserPreferredName());
        if (builder == null)
            return;
        builder.FooterRequestedBy(Context.User);

        await ReplyAsync(embed: builder.Build());
    }

    [Command("Weather"), Priority(20)]
    [Summary("Attempts to provide the weather of the city provided.")]
    public async Task CurentWeather(params string[] city)
    {
        var builder = await WeatherEmbed(string.Join(" ", city));
        if (builder == null)
            return;

        await ReplyAsync(embed: builder.Build());
    }

    #endregion // Weather

    #region Pollution

    private async Task<EmbedBuilder?> PollutionEmbed(string city, string replaceCityWith = "")
    {
        WeatherContainer.Result? res = await WeatherService.GetWeather(city: city);
        if (!await IsResultsValid(res) || res is null)
            return null;

        return await WeatherService.PollutionCard(res, replaceCityWith);
    }

    [Command("Pollution"), HideFromHelp, Priority(21)]
    [Summary("Attempts to provide the pollution conditions of the user provided.")]
    public async Task Pollution(IUser? user = null)
    {
        user ??= Context.User;
        if (!await DoesUserHaveDefaultCity(user))
            return;

        var city = await UserExtendedService.GetUserDefaultCity(user);
        var builder = await PollutionEmbed(city, user.GetUserPreferredName());
        if (builder == null)
            return;
        builder.FooterRequestedBy(Context.User);

        await ReplyAsync(embed: builder.Build());
    }

    [Command("Pollution"), Priority(21)]
    [Summary("Attempts to provide the pollution conditions of the city provided.")]
    public async Task Pollution(params string[] city)
    {
        var builder = await PollutionEmbed(string.Join(" ", city));
        if (builder == null)
            return;

        await ReplyAsync(embed: builder.Build());
    }

    #endregion // Pollution

    #region Time

    private async Task<EmbedBuilder?> TimeEmbed(string city, string replaceCityWith = "")
    {
        WeatherContainer.Result? res = await WeatherService.GetWeather(city: city);
        if (!await IsResultsValid(res) || res is null)
            return null;

        return WeatherCards.Time(res, replaceCityWith);
    }

    [Command("Time"), HideFromHelp, Priority(22)]
    [Summary("Attempts to provide the time of the user provided.")]
    public async Task Time(IUser? user = null)
    {
        user ??= Context.User;
        if (!await DoesUserHaveDefaultCity(user))
            return;

        var city = await UserExtendedService.GetUserDefaultCity(user);
        var builder = await TimeEmbed(city, user.GetUserPreferredName());
        if (builder == null)
            return;
        builder.FooterRequestedBy(Context.User);

        await ReplyAsync(embed: builder.Build());
    }

    [Command("Time"), Priority(22)]
    [Summary("Attempts to provide the time of the city/location provided.")]
    public async Task Time(params string[] city)
    {
        var builder = await TimeEmbed(string.Join(" ", city));
        if (builder == null)
            return;

        await ReplyAsync(embed: builder.Build());
    }

    #endregion // Time

    #region Utility Methods

    private async Task<bool> IsResultsValid<T>(T res)
    {
        if (!object.Equals(res, default(T))) return true;

        await ReplyAsync(WeatherCards.NoResults);
        return false;
    }
    private async Task<bool> DoesUserHaveDefaultCity(IUser user)
    {
        // If they do, return true
        if (await UserExtendedService.DoesUserHaveDefaultCity(user)) return true;

        // Otherwise respond and return false
        var uname = user.GetUserPreferredName();
        await ReplyAsync($"User {uname} does not have a default city set.", allowedMentions: AllowedMentions.None);
        return false;
    }

    #endregion Utility Methods

    #region City Settings

    [Command("SetCity"), Priority(100)]
    [Alias("SetDefaultCity")]
    [Summary("Set 'Default City' which can be used by various commands.")]
    public async Task SetDefaultCity(params string[] city)
    {
        var uname = Context.User.GetUserPreferredName();
        var fullCityName = string.Join(" ", city);
        var (exists, result) = await WeatherService.CityExists(fullCityName);
        if (!exists || result is null)
        {
            await ReplyAsync($"Sorry, {uname}, but I couldn't find a city with that name.", allowedMentions: AllowedMentions.None).DeleteAfterSeconds(30)!;
            await Context.Message.DeleteCommandMessageAsync(BotDeletions);
            return;
        }
        await UserExtendedService.SetUserDefaultCity(Context.User, result.name);
        await ReplyAsync($"{uname}, your default city has been set to {result.name}.", allowedMentions: AllowedMentions.None);
    }

    [Command("RemoveCity"), Priority(100)]
    [Alias("RemoveDefaultCity")]
    [Summary("Remove 'Default City' which can be used by various commands.")]
    public async Task RemoveDefaultCity()
    {
        var uname = Context.User.GetUserPreferredName();
        if (!await UserExtendedService.DoesUserHaveDefaultCity(Context.User))
        {
            await ReplyAsync($"{uname}, you don't have a default city set.", allowedMentions: AllowedMentions.None).DeleteAfterSeconds(30)!;
            await Context.Message.DeleteCommandMessageAsync(BotDeletions);
            return;
        }
        await UserExtendedService.RemoveUserDefaultCity(Context.User);
        await ReplyAsync($"{uname}, your default city has been removed.", allowedMentions: AllowedMentions.None);
    }

    #endregion City Settings
}
