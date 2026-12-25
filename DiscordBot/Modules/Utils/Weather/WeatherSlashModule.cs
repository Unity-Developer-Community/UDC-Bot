using Discord.Interactions;
using DiscordBot.Services;

namespace DiscordBot.Modules.Utils.Weather;

public class WeatherSlashModule : InteractionModuleBase<SocketInteractionContext>
{
    private const string CityDescription = "A city, for example Wellington, NZ (without it: a member's default city)";
    private const string UserDescription = "Whose default city to use (yours if left empty)";

    public WeatherService WeatherService { get; set; } = null!;
    public UserExtendedService UserExtendedService { get; set; } = null!;

    [SlashCommand("weather", "Current weather in a city, or in a member's default city")]
    public Task Weather(
        [Summary("city", CityDescription)] string? city = null,
        [Summary("user", UserDescription)] IUser? user = null) =>
        Report("weather", city, user, (res, name) => Task.FromResult<EmbedBuilder?>(WeatherCards.Weather(res, name)));

    [SlashCommand("temperature", "Current temperature in a city, or in a member's default city")]
    public Task Temperature(
        [Summary("city", CityDescription)] string? city = null,
        [Summary("user", UserDescription)] IUser? user = null) =>
        Report("temperature", city, user, (res, name) => Task.FromResult<EmbedBuilder?>(WeatherCards.Temperature(res, name)));

    [SlashCommand("pollution", "Air quality in a city, or in a member's default city")]
    public Task Pollution(
        [Summary("city", CityDescription)] string? city = null,
        [Summary("user", UserDescription)] IUser? user = null) =>
        Report("pollution", city, user, (res, name) => WeatherService.PollutionCard(res, name));

    [SlashCommand("time", "Local time in a city, or in a member's default city")]
    public Task Time(
        [Summary("city", CityDescription)] string? city = null,
        [Summary("user", UserDescription)] IUser? user = null) =>
        Report("time", city, user, (res, name) => Task.FromResult<EmbedBuilder?>(WeatherCards.Time(res, name)));

    private Task Report(string command, string? city, IUser? user,
        Func<WeatherContainer.Result, string, Task<EmbedBuilder?>> card) =>
        Context.Interaction.DeferAndRunAsync(command, async () =>
        {
            // A default city is never named: the card carries the member's name instead.
            var name = string.Empty;
            if (string.IsNullOrWhiteSpace(city))
            {
                user ??= Context.User;
                name = user.GetUserPreferredName();
                if (!await UserExtendedService.DoesUserHaveDefaultCity(user))
                {
                    await FollowupAsync($"User {name} does not have a default city set.", allowedMentions: AllowedMentions.None);
                    return;
                }
                city = await UserExtendedService.GetUserDefaultCity(user);
            }

            var res = await WeatherService.GetWeather(city);
            var builder = res == null ? null : await card(res, name);
            if (builder == null)
            {
                await FollowupAsync(WeatherCards.NoResults);
                return;
            }

            if (name.Length > 0)
                builder.FooterRequestedBy(Context.User);
            await FollowupAsync(embed: builder.Build());
        });

    [Group("city", "Your default city for the weather and time commands")]
    public class CityCommands : InteractionModuleBase<SocketInteractionContext>
    {
        public WeatherService WeatherService { get; set; } = null!;
        public UserExtendedService UserExtendedService { get; set; } = null!;

        [SlashCommand("set", "Set your default city")]
        public Task Set([Summary("city", "A city, for example Wellington, NZ")] string city) =>
            Context.Interaction.DeferAndRunAsync("city set", async () =>
            {
                var (exists, result) = await WeatherService.CityExists(city);
                if (!exists || result is null)
                {
                    await FollowupAsync("Sorry, I couldn't find a city with that name.", ephemeral: true);
                    return;
                }

                var saved = await UserExtendedService.SetUserDefaultCity(Context.User, result.name);
                await FollowupAsync(saved
                    ? $"Your default city has been set to {result.name}."
                    : InteractionExtensions.FailedText, ephemeral: true, allowedMentions: AllowedMentions.None);
            }, ephemeral: true);

        [SlashCommand("remove", "Remove your default city")]
        public Task Remove() =>
            Context.Interaction.DeferAndRunAsync("city remove", async () =>
            {
                if (!await UserExtendedService.DoesUserHaveDefaultCity(Context.User))
                {
                    await FollowupAsync("You don't have a default city set.", ephemeral: true);
                    return;
                }

                var removed = await UserExtendedService.RemoveUserDefaultCity(Context.User);
                await FollowupAsync(removed ? "Your default city has been removed." : InteractionExtensions.FailedText,
                    ephemeral: true);
            }, ephemeral: true);
    }
}
