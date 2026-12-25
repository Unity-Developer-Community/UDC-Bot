using DiscordBot.Extensions;

namespace DiscordBot.Tests.Extensions;

public class InternetExtensionsTests
{
    [Theory]
    [InlineData("https://api.example.com/data/weather?q=my%20town&appid=secret", "api.example.com")]
    [InlineData("https://example.com/what-a-member-typed", "example.com")]
    [InlineData("what a member typed", "an invalid URL")]
    public void HostForLog_DropsEverythingButTheHost(string url, string expected) =>
        Assert.Equal(expected, InternetExtensions.HostForLog(url));
}
