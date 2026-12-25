namespace DiscordBot.Extensions;

public static class InteractionExtensions
{
    public const string FailedText = "❌ That didn't work. Please try again later.";

    /// <summary>
    /// Defers, then runs <paramref name="work"/>, which follows up. When it throws, the caller is told and the log gets
    /// the type of the error and where it happened, never its message: that can quote what the member typed.
    /// </summary>
    public static async Task DeferAndRunAsync(this IDiscordInteraction interaction, string command, Func<Task> work,
        bool ephemeral = false)
    {
        await interaction.DeferAsync(ephemeral);
        try
        {
            await work();
        }
        catch (Exception e)
        {
            LoggingService.LogToConsole($"[/{command}] {e.GetType().Name}\n{e.StackTrace}", ExtendedLogSeverity.LowWarning);
            await interaction.FollowupAsync(FailedText, ephemeral: true);
        }
    }
}
