using DiscordBot.Settings;

namespace DiscordBot.Services.Moderation;

/// <summary>What the guard needs to know about one version of a message: its attachments and its text.</summary>
public sealed record ImageSpamMessageState(IReadOnlyList<ulong> AttachmentIds, IReadOnlyList<AttachmentShape> Shapes, string Text);

public enum ImageSpamEditKind
{
    /// <summary>Not an edit that added images: ignore it.</summary>
    None,
    /// <summary>Images were added: count the message like a new image post.</summary>
    Hit,
    /// <summary>Images were edited into a short message soon after posting it: trigger at once.</summary>
    QuickEdit,
}

/// <summary>Decides whether a message edit added images, and whether it is the scam's quick edit. Pure, so tests call it directly.</summary>
public static class ImageSpamEdit
{
    /// <param name="before">The message as cached before the edit; the caller ignores edits it has no cached copy for.</param>
    /// <param name="after">The message after the edit.</param>
    /// <param name="postedAt">When the message was posted.</param>
    /// <param name="editedAt">The edit time Discord reports, or null when the message has no edit timestamp (nothing was edited).</param>
    public static ImageSpamEditKind Classify(ImageSpamMessageState before, ImageSpamMessageState after, DateTimeOffset postedAt, DateTimeOffset? editedAt,
        ImageSpamEditSettings settings)
    {
        if (!settings.Enabled || editedAt is not { } edited)
            return ImageSpamEditKind.None;

        // An unfurled link changes embeds, not attachments, so only a new attachment id counts.
        if (!after.AttachmentIds.Any(id => !before.AttachmentIds.Contains(id)))
            return ImageSpamEditKind.None;
        if (ImageSpamShape.ImageCount(after.Shapes, null) < 1)
            return ImageSpamEditKind.None;

        var originalText = before.Text.Trim();
        var quick = settings.QuickEditSeconds > 0
            && edited - postedAt <= TimeSpan.FromSeconds(settings.QuickEditSeconds)
            && before.AttachmentIds.Count == 0
            && originalText.Length < settings.MaxOriginalTextLength
            && after.Text.Trim().Length <= originalText.Length;
        return quick ? ImageSpamEditKind.QuickEdit : ImageSpamEditKind.Hit;
    }
}
