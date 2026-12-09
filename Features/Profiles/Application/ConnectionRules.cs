using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Features.Profiles.Domain.Entities;
using Wedding_Proposal_BE.Features.Profiles.Domain.Enums;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;

namespace Wedding_Proposal_BE.Features.Profiles.Application;

/// The connection between two users as ProfileAccessPolicy sees it.
public readonly record struct ConnectionInfo(bool IsConnected, bool OwnerIsRequester);

/// Connection/subscription lookups shared by every feature that applies ProfileAccessPolicy
/// (profiles, messages), so they read the same rows the same way.
public static class ConnectionRules
{
    /// Both request rows between the pair: viewer→owner (Forward) and owner→viewer (Reverse).
    /// Older data can hold one row each way, so callers consider both.
    public static async Task<(ProfileConnectionRequest? Forward, ProfileConnectionRequest? Reverse)> LoadRequestPairAsync(
        this AppDbContext db, Guid viewerUserId, Guid ownerUserId)
    {
        var rows = await db.ProfileConnectionRequests
            .Where(r => (r.RequesterUserId == viewerUserId && r.TargetUserId == ownerUserId) ||
                        (r.RequesterUserId == ownerUserId && r.TargetUserId == viewerUserId))
            .ToListAsync();

        return (rows.FirstOrDefault(r => r.RequesterUserId == viewerUserId),
                rows.FirstOrDefault(r => r.RequesterUserId == ownerUserId));
    }

    public static ConnectionInfo ToConnectionInfo(ProfileConnectionRequest? forward, ProfileConnectionRequest? reverse) => new(
        forward?.Status == ConnectionStatus.Accepted || reverse?.Status == ConnectionStatus.Accepted,
        // A declined row is not an offer: only the owner's live (pending/accepted) request counts.
        reverse is { Status: ConnectionStatus.Sent or ConnectionStatus.Accepted });

    public static async Task<ConnectionInfo> GetConnectionAsync(this AppDbContext db, Guid viewerUserId, Guid ownerUserId)
    {
        var (forward, reverse) = await db.LoadRequestPairAsync(viewerUserId, ownerUserId);
        return ToConnectionInfo(forward, reverse);
    }

    /// Paid (Gold) membership lives on the profile. No profile means not paid.
    public static Task<bool> IsPaidAsync(this AppDbContext db, Guid userId) =>
        db.Profiles.Where(p => p.UserId == userId).Select(p => p.IsGold).FirstOrDefaultAsync();
}
