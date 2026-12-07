namespace DiscordBot.Services.Fun.Casino;

/// <summary>Where <see cref="CasinoMemberSyncService"/> reads the guild's members: the guild in production, a fake in tests.</summary>
public interface ICasinoMemberSource
{
    /// <summary>
    /// <c>true</c> only when the guild is available and its member list is complete. A member missing from an incomplete
    /// list may simply not be downloaded yet, so only a complete list proves they left.
    /// </summary>
    bool HasFullMemberList { get; }

    /// <summary>The member's current display name, <c>null</c> when they are not in the list.</summary>
    string? GetDisplayName(string userId);

    /// <summary>A member joined, left or was renamed: their ID and new display name, <c>null</c> when they left.</summary>
    event Func<string, string?, Task>? MemberChanged;
}
