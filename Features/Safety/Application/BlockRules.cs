using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;

namespace Wedding_Proposal_BE.Features.Safety.Application;

/// Block checks shared by every feature that lets two users interact (profiles, discover,
/// requests, favourites, messages). A block in either direction separates the pair.
public static class BlockRules
{
    public const string BlockedByYouCode = "USER_BLOCKED";
    public const string BlockedByYouMessage = "You have blocked this profile. Unblock them to continue.";

    /// Shown to the person who was blocked. Deliberately doesn't say "blocked", the same way
    /// their profile simply stops being findable.
    public const string UnavailableCode = "PROFILE_UNAVAILABLE";
    public const string UnavailableMessage = "This profile is no longer available.";

    public static Task<bool> HasBlockedAsync(this AppDbContext db, Guid blockerUserId, Guid blockedUserId) =>
        db.UserBlocks.AnyAsync(b => b.BlockerUserId == blockerUserId && b.BlockedUserId == blockedUserId);

    /// Every user that `userId` has blocked or been blocked by.
    public static async Task<HashSet<Guid>> BlockedPeerIdsAsync(this AppDbContext db, Guid userId)
    {
        var ids = await db.UserBlocks
            .Where(b => b.BlockerUserId == userId || b.BlockedUserId == userId)
            .Select(b => b.BlockerUserId == userId ? b.BlockedUserId : b.BlockerUserId)
            .ToListAsync();
        return ids.ToHashSet();
    }

    /// Null when the pair may interact; otherwise the (code, message) to fail with, phrased
    /// for whichever side `actorUserId` is on.
    public static async Task<(string Code, string Message)?> GetBlockErrorAsync(this AppDbContext db, Guid actorUserId, Guid otherUserId)
    {
        if (await db.HasBlockedAsync(actorUserId, otherUserId))
        {
            return (BlockedByYouCode, BlockedByYouMessage);
        }

        if (await db.HasBlockedAsync(otherUserId, actorUserId))
        {
            return (UnavailableCode, UnavailableMessage);
        }

        return null;
    }
}
