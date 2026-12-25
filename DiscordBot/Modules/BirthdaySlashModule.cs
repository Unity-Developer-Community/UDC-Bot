using System.Text;
using Discord.Interactions;
using Discord.WebSocket;
using DiscordBot.Domain;
using DiscordBot.Extensions;
using DiscordBot.Services;

namespace DiscordBot.Modules;

[Group("bday", "Birthday-related commands")]
public class BirthdaySlashModule : InteractionModuleBase
{
    public DatabaseService DatabaseService { get; set; }
    public ILoggingService LoggingService { get; set; }

    [SlashCommand("show", "Shows upcoming birthdays, or a specific user's birthday")]
    public async Task ShowBirthday(
        [Summary(description: "Number of upcoming birthday dates to show (min 1, max 10). Ignored when a user is specified.")]
        [MinValue(1)]
        [MaxValue(10)]
        int count = 3,
        [Summary(description: "Show this user's birthday instead of the upcoming birthdays")]
        IUser? user = null)
    {
        await Context.Interaction.DeferAsync();

        if (user != null)
        {
            await ShowUserBirthdayAsync(user);
            return;
        }

        try
        {
            var upcomingBirthdayGroups = await GetUpcomingBirthdayGroups(count);

            if (upcomingBirthdayGroups.Count == 0)
            {
                await Context.Interaction.FollowupAsync("**No upcoming birthdays found!**");
                return;
            }

            var embed = new EmbedBuilder()
                .WithColor(Color.Orange)
                .WithTitle("🎂 Upcoming Birthdays");

            var today = DateTime.Today;
            var descriptionBuilder = new StringBuilder();

            for (var groupIndex = 0; groupIndex < upcomingBirthdayGroups.Count; groupIndex++)
            {
                var birthdayGroup = upcomingBirthdayGroups[groupIndex];

                if (groupIndex > 0)
                {
                    descriptionBuilder.AppendLine();
                    descriptionBuilder.AppendLine();
                }

                descriptionBuilder.AppendLine($"**{FormatUpcomingTimeframe(today, birthdayGroup.NextDate)}**");

                foreach (var userBirthday in birthdayGroup.Users)
                {
                    var displayName = await ResolveDisplayName(userBirthday.UserID);
                    var age = userBirthday.Birthday.HasValue
                        ? Birthdays.Age(userBirthday.Birthday.Value, birthdayGroup.NextDate)
                        : null;
                    var ageString = age.HasValue ? $" (turns {age.Value})" : "";

                    descriptionBuilder.AppendLine($"🎂 **{displayName}**{ageString}");
                }
            }

            embed.WithDescription(descriptionBuilder.ToString());
            await Context.Interaction.FollowupAsync(embed: embed.Build());
        }
        catch (Exception e)
        {
            await LoggingService.LogAction($"Error getting next birthdays: {e.Message}", ExtendedLogSeverity.Warning);
            await Context.Interaction.FollowupAsync("**Error fetching upcoming birthdays.**");
        }
    }

    [UserCommand("View Birthday")]
    public async Task ViewUserBirthdayContext(IUser user)
    {
        await Context.Interaction.DeferAsync(ephemeral: true);

        await ShowUserBirthdayAsync(user);
    }

    private async Task ShowUserBirthdayAsync(IUser user)
    {
        try
        {
            var query = DatabaseService.Query;
            if (user is not SocketGuildUser || query == null)
            {
                await Context.Interaction.FollowupAsync($"Sorry, I couldn't access **{user.Username}**'s data.");
                return;
            }

            var birthday = await query.GetBirthday(user.Id.ToString());

            if (birthday == null)
            {
                await Context.Interaction.FollowupAsync(
                    $"Sorry, **{user.Username}** hasn't set their birthday yet. They can use `/bday set` to add it!");
                return;
            }

            var guildUser = await Context.Guild.GetUserAsync(user.Id);
            var displayName = guildUser?.DisplayName ?? user.Username;

            var age = Birthdays.Age(birthday.Value, DateTime.Today);
            var ageString = age.HasValue ? $" ({age}yo)" : "";

            var embed = new EmbedBuilder()
                .WithColor(Color.Blue)
                .WithTitle($"🎂 {displayName}'s Birthday")
                .WithDescription($"**{Birthdays.FormatDayFirst(birthday.Value)}**{ageString}")
                .WithFooter($"Use `/bday set` to add or update your birthday")
                .Build();

            await Context.Interaction.FollowupAsync(embed: embed);
        }
        catch (Exception e)
        {
            await LoggingService.LogAction($"Error getting birthday for user {user.Id}: {e.Message}", ExtendedLogSeverity.Warning);
            await Context.Interaction.FollowupAsync($"Sorry, I couldn't retrieve **{user.Username}**'s birthday.");
        }
    }

    [SlashCommand("set", "Set your birthday")]
    public async Task SetBirthday(
        [Summary(description: "DD/MM/YYYY or DD/MM: the year is optional (e.g., 15/03/1990 or 15/03)")] string date)
    {
        await Context.Interaction.DeferAsync(ephemeral: true);

        if (!Birthdays.TryParse(date, out var birthday))
        {
            await Context.Interaction.FollowupAsync("Invalid date format. Please use DD/MM/YYYY or DD/MM format (e.g., 15/03/1990 or 15/03).", ephemeral: true);
            return;
        }

        try
        {
            var user = await DatabaseService.GetOrAddUser(Context.User as SocketGuildUser);
            if (user == null)
            {
                await Context.Interaction.FollowupAsync("Failed to access your user data.", ephemeral: true);
                return;
            }

            await DatabaseService.Query.UpdateBirthday(user.UserID, birthday);
            var seen = Birthdays.HasYear(birthday)
                ? "Everyone in the server can see it, and your age. To remove the year, set it again as DD/MM."
                : "Everyone in the server can see it.";
            await Context.Interaction.FollowupAsync($"Your birthday has been set to **{Birthdays.Format(birthday)}**! 🎂\n{seen}", ephemeral: true);
        }
        catch (Exception e)
        {
            await LoggingService.LogAction($"Error setting birthday for user {Context.User.Id}: {e.Message}", ExtendedLogSeverity.Warning);
            await Context.Interaction.FollowupAsync("An error occurred while setting your birthday.", ephemeral: true);
        }
    }

    [SlashCommand("del", "Remove your birthday")]
    public async Task RemoveBirthday()
    {
        await Context.Interaction.DeferAsync(ephemeral: true);

        try
        {
            var user = await DatabaseService.GetOrAddUser(Context.User as SocketGuildUser);
            if (user == null)
            {
                await Context.Interaction.FollowupAsync("Failed to access your user data.", ephemeral: true);
                return;
            }

            var currentBirthday = await DatabaseService.Query.GetBirthday(user.UserID);
            if (currentBirthday == null)
            {
                await Context.Interaction.FollowupAsync("You don't have a birthday set.", ephemeral: true);
                return;
            }

            await DatabaseService.Query.UpdateBirthday(user.UserID, null);
            await Context.Interaction.FollowupAsync("Your birthday has been removed.", ephemeral: true);
        }
        catch (Exception e)
        {
            await LoggingService.LogAction($"Error removing birthday for user {Context.User.Id}: {e.Message}", ExtendedLogSeverity.Warning);
            await Context.Interaction.FollowupAsync("An error occurred while removing your birthday.", ephemeral: true);
        }
    }

    private static string FormatUpcomingTimeframe(DateTime today, DateTime nextOccurrence)
    {
        var daysUntil = (nextOccurrence - today).Days;
        if (daysUntil == 0)
        {
            return "Today! 🎉";
        }

        if (daysUntil == 1)
        {
            return "Tomorrow!";
        }

        return $"In {daysUntil} days ({nextOccurrence:MMMM dd})";
    }

    private async Task<string> ResolveDisplayName(string userId)
    {
        if (!ulong.TryParse(userId, out var discordUserId))
        {
            return $"Unknown User ({userId})";
        }

        var user = await Context.Guild.GetUserAsync(discordUserId);
        return user?.DisplayName ?? user?.Username ?? $"Unknown User ({userId})";
    }

    private async Task<List<UpcomingBirthdayGroup>> GetUpcomingBirthdayGroups(int numberOfDates)
    {
        var allBirthdays = await DatabaseService.Query.GetAllBirthdays();
        var today = DateTime.Today;

        return allBirthdays
            .Where(u => u.Birthday.HasValue)
            .GroupBy(u => Birthdays.Next(u.Birthday!.Value, today))
            .OrderBy(g => g.Key)
            .Take(numberOfDates)
            .Select(g => new UpcomingBirthdayGroup
            {
                NextDate = g.Key,
                Users = g.OrderBy(u => u.UserID).ToList()
            })
            .ToList();
    }

    private sealed class UpcomingBirthdayGroup
    {
        public DateTime NextDate { get; init; }
        public List<ServerUser> Users { get; init; } = new();
    }
}