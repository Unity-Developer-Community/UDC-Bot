using DiscordBot.Settings;

namespace DiscordBot.Services.Moderation;

/// <summary>One earlier message of a chat, reduced to what the quiet check needs.</summary>
public sealed record ImageSpamChatMessage(ulong AuthorId, bool IsBotOrWebhook, DateTimeOffset At);

/// <summary>What to do with an image post or image edit in the text chat of a voice channel.</summary>
public enum ImageSpamVoiceStep
{
    /// <summary>The voice rules don't apply: count it like any image post.</summary>
    None,
    /// <summary>A quick image edit: trigger at once.</summary>
    QuickEdit,
    /// <summary>No human is connected: trigger at once if the chat turns out to be quiet.</summary>
    CheckQuiet,
}

/// <summary>The voice chat rules, pure so tests call them directly.</summary>
public static class ImageSpamVoice
{
    /// <summary>
    /// Decides the first step from what the gateway already knows.
    /// </summary>
    /// <param name="editDelay">Edited minus posted time for an images-added edit, or null for a new post.</param>
    /// <param name="humansConnected">Whether any non-bot user is connected to the voice channel.</param>
    public static ImageSpamVoiceStep Decide(TimeSpan? editDelay, bool humansConnected, ImageSpamVoiceSettings voice, ImageSpamEditSettings edit)
    {
        if (!voice.Enabled)
            return ImageSpamVoiceStep.None;

        if (editDelay is { } delay)
        {
            var seconds = humansConnected ? voice.ConnectedQuickEditSeconds : edit.QuickEditSeconds;
            if (seconds > 0 && delay <= TimeSpan.FromSeconds(seconds))
                return ImageSpamVoiceStep.QuickEdit;
        }

        return humansConnected ? ImageSpamVoiceStep.None : ImageSpamVoiceStep.CheckQuiet;
    }

    /// <summary>
    /// The chat is quiet when no other non-bot, non-webhook author posted within <paramref name="quietMinutes"/> before
    /// <paramref name="messageAt"/>. The poster's own earlier messages and bots don't count; no messages at all is quiet.
    /// </summary>
    public static bool IsQuiet(IEnumerable<ImageSpamChatMessage> earlier, ulong posterId, DateTimeOffset messageAt, int quietMinutes)
    {
        var since = messageAt - TimeSpan.FromMinutes(quietMinutes);
        return !earlier.Any(m => m.AuthorId != posterId && !m.IsBotOrWebhook && m.At >= since && m.At <= messageAt);
    }
}
