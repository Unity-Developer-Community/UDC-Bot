namespace DiscordBot.Services.Code;

/// <summary>What <c>codetip</c> posts: how to format code in a message.</summary>
public static class CodeTipMessage
{
    private static readonly string Example =
        @"\`\`\`cs" + Environment.NewLine +
        "Write your code on new line here." + Environment.NewLine +
        @"\`\`\`" + Environment.NewLine;

    /// <summary>The tip, addressed to <paramref name="user"/> when there is one.</summary>
    public static string For(IUser? user) =>
        (user != null ? user.Mention + ", " : "") + "When posting code, format it like so:" + Environment.NewLine +
        Example;
}
