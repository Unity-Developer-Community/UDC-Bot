using DiscordBot.Settings;

namespace DiscordBot.Services.Moderation;

/// <summary>
/// A message whose attachments are all images. <paramref name="ImageCount"/> is how many it has;
/// <paramref name="AddedByEdit"/> is set when the images were added by editing the message.
/// </summary>
public sealed record ImageSpamHit(ulong ChannelId, ulong MessageId, DateTimeOffset At, string Text, IReadOnlyList<string> FileNames, int ImageCount,
    bool AddedByEdit = false);

public enum ImageSpamOutcome
{
    /// <summary>No rule matches yet: remembered, no action.</summary>
    Recorded,
    /// <summary>A rule matched within the window: act on every hit returned.</summary>
    Triggered,
    /// <summary>The user was already actioned in this window: delete this message only.</summary>
    AlreadyActioned,
}

/// <summary>
/// How many distinct channels trigger each rule; 0 means the rule is off. A post with exactly one image uses
/// <see cref="SingleImageChannels"/>, exactly <see cref="FourImageCount"/> <see cref="FourImageChannels"/>, any other
/// count <see cref="OtherCountChannels"/>. <see cref="MixedChannels"/> counts image posts of any count.
/// </summary>
public sealed record ImageSpamThresholds(int SingleImageChannels, int FourImageChannels, int OtherCountChannels, int MixedChannels)
{
    public const int FourImageCount = 4;

    public static ImageSpamThresholds From(ImageSpamGuardSettings settings) => new(
        ChannelsOf(settings.SingleImage), ChannelsOf(settings.FourImages), ChannelsOf(settings.OtherCount), ChannelsOf(settings.Mixed));

    private static int ChannelsOf(ImageSpamRuleSettings? rule) => rule is { Enabled: true, Channels: > 0 } ? rule.Channels : 0;

    /// <summary>Distinct channels needed for posts with exactly <paramref name="imageCount"/> images (0: off).</summary>
    public int ChannelsFor(int imageCount) => imageCount switch
    {
        < 1 => 0,
        1 => SingleImageChannels,
        FourImageCount => FourImageChannels,
        _ => OtherCountChannels,
    };
}

public enum ImageSpamRuleKind
{
    /// <summary>Posts with the same exact image count, spread over enough channels.</summary>
    ExactCount,
    /// <summary>Image posts of any count, spread over enough channels.</summary>
    Mixed,
    /// <summary>Images edited into a short message soon after it was posted: no channel count needed.</summary>
    QuickEdit,
    /// <summary>An image post or edit in the chat of a voice channel with no human connected and no one else talking: no channel count needed.</summary>
    VoiceEmptyQuiet,
    /// <summary>Images edited into a message in a voice channel's chat soon after posting it: no channel count needed.</summary>
    VoiceQuickEdit,
}

/// <summary>
/// The rule that fired. <paramref name="ImageCount"/> is 0 for <see cref="ImageSpamRuleKind.Mixed"/>;
/// <paramref name="Seconds"/> only applies to <see cref="ImageSpamRuleKind.QuickEdit"/>, where <paramref name="Channels"/> is 0.
/// </summary>
public sealed record ImageSpamRule(ImageSpamRuleKind Kind, int ImageCount, int Channels, int Seconds = 0)
{
    public string Description => Kind switch
    {
        ImageSpamRuleKind.ExactCount => $"exactly {ImageCount} image{(ImageCount == 1 ? "" : "s")} in {Channels} channels",
        ImageSpamRuleKind.QuickEdit => $"images edited into a short message within {Seconds} seconds of posting it",
        ImageSpamRuleKind.VoiceEmptyQuiet => "images in the chat of an empty, quiet voice channel",
        ImageSpamRuleKind.VoiceQuickEdit => "images edited into a message in a voice channel's chat",
        _ => $"image posts in {Channels} different channels",
    };
}

public sealed record ImageSpamResult(ImageSpamOutcome Outcome, IReadOnlyList<ImageSpamHit> Hits, ImageSpamRule? Rule = null);

/// <summary>
/// Remembers all-image messages per user in a sliding window and triggers once they span enough
/// distinct channels (see <see cref="ImageSpamThresholds"/>), so repeated screenshots in one help
/// thread don't count. Thread-safe, in memory only.
/// </summary>
public sealed class ImageSpamTracker
{
    private readonly object _lock = new();
    private readonly Dictionary<ulong, List<ImageSpamHit>> _hits = new();
    private readonly Dictionary<ulong, DateTimeOffset> _actionedUntil = new();
    private readonly ImageSpamThresholds _thresholds;

    public TimeSpan Window { get; }

    public ImageSpamTracker(TimeSpan window, ImageSpamThresholds thresholds)
    {
        Window = window;
        _thresholds = thresholds;
    }

    public ImageSpamResult Record(ulong userId, ImageSpamHit hit)
    {
        lock (_lock)
        {
            Prune(hit.At);

            if (_actionedUntil.TryGetValue(userId, out var until) && hit.At < until)
                return new ImageSpamResult(ImageSpamOutcome.AlreadyActioned, [hit]);

            if (!_hits.TryGetValue(userId, out var hits))
                _hits[userId] = hits = [];
            AddOrReplace(hits, hit);

            if (Evaluate(hits, hit) is not { } rule)
                return new ImageSpamResult(ImageSpamOutcome.Recorded, [hit]);

            _hits.Remove(userId);
            _actionedUntil[userId] = hit.At + Window;
            return new ImageSpamResult(ImageSpamOutcome.Triggered, hits.ToList(), rule);
        }
    }

    /// <summary>
    /// Triggers at once with <paramref name="rule"/>, whatever the channel counts: returns the remembered hits plus
    /// <paramref name="hit"/> and starts the actioned window. Inside the window it returns <see cref="ImageSpamOutcome.AlreadyActioned"/>.
    /// </summary>
    public ImageSpamResult Trigger(ulong userId, ImageSpamHit hit, ImageSpamRule rule)
    {
        lock (_lock)
        {
            Prune(hit.At);

            if (_actionedUntil.TryGetValue(userId, out var until) && hit.At < until)
                return new ImageSpamResult(ImageSpamOutcome.AlreadyActioned, [hit]);

            var hits = _hits.TryGetValue(userId, out var remembered) ? remembered : [];
            AddOrReplace(hits, hit);

            _hits.Remove(userId);
            _actionedUntil[userId] = hit.At + Window;
            return new ImageSpamResult(ImageSpamOutcome.Triggered, hits.ToList(), rule);
        }
    }

    /// <summary>A message seen again (images added by an edit) replaces its earlier hit instead of counting twice.</summary>
    private static void AddOrReplace(List<ImageSpamHit> hits, ImageSpamHit hit)
    {
        var index = hits.FindIndex(h => h.MessageId == hit.MessageId);
        if (index >= 0)
            hits[index] = hit;
        else
            hits.Add(hit);
    }

    /// <summary>Only the new hit can have made a rule match, so the exact-count rule checked is the hit's own.</summary>
    private ImageSpamRule? Evaluate(List<ImageSpamHit> hits, ImageSpamHit latest)
    {
        var needed = _thresholds.ChannelsFor(latest.ImageCount);
        if (needed >= 1)
        {
            var channels = hits.Where(h => h.ImageCount == latest.ImageCount).Select(h => h.ChannelId).Distinct().Count();
            if (channels >= needed)
                return new ImageSpamRule(ImageSpamRuleKind.ExactCount, latest.ImageCount, channels);
        }

        if (_thresholds.MixedChannels >= 1)
        {
            var channels = hits.Select(h => h.ChannelId).Distinct().Count();
            if (channels >= _thresholds.MixedChannels)
                return new ImageSpamRule(ImageSpamRuleKind.Mixed, 0, channels);
        }
        return null;
    }

    private void Prune(DateTimeOffset now)
    {
        foreach (var (userId, hits) in _hits.ToList())
        {
            hits.RemoveAll(h => now - h.At > Window);
            if (hits.Count == 0)
                _hits.Remove(userId);
        }
        foreach (var (userId, until) in _actionedUntil.ToList())
        {
            if (now >= until)
                _actionedUntil.Remove(userId);
        }
    }
}

public sealed record AttachmentShape(string Filename, string? ContentType);

/// <summary>The scam shape: a message whose attachments are all images (or a forward of such a message).</summary>
public static class ImageSpamShape
{
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".gif", ".webp"];

    public static bool IsImage(AttachmentShape attachment) =>
        attachment.ContentType != null
            ? attachment.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
            : ImageExtensions.Any(ext => attachment.Filename.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

    /// <param name="attachments">The message's own attachments.</param>
    /// <param name="forwarded">Attachments of the first forwarded message, used when the message has none.</param>
    /// <returns>The number of images, or 0 when there are no attachments or any of them isn't an image.</returns>
    public static int ImageCount(IReadOnlyList<AttachmentShape> attachments, IReadOnlyList<AttachmentShape>? forwarded)
    {
        var set = attachments.Count > 0 ? attachments : forwarded ?? [];
        return set.All(IsImage) ? set.Count : 0;
    }
}
