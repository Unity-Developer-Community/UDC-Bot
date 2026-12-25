using System.Net;
using System.Net.Http;

namespace DiscordBot.Extensions;

public static class InternetExtensions
{
    private static readonly HttpClient _httpClient = new();

    /// <summary>Only the host of a URL, for log lines: the rest can hold what a member typed in a command, or an API key.</summary>
    public static string HostForLog(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "an invalid URL";

    public static async Task<string> GetHttpContents(string uri)
    {
        try
        {
            return await _httpClient.GetStringAsync(uri);
        }
        catch (Exception e)
        {
            LoggingService.LogToConsole($"Error trying to load HTTP content.\rER: {e.Message}", Discord.LogSeverity.Warning);
            return string.Empty;
        }
    }
}