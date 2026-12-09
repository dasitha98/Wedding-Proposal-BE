using Wedding_Proposal_BE.Features.Profiles.Domain.Enums;

namespace Wedding_Proposal_BE.Features.Profiles.Domain.Entities;

/// One row per (requester, target) pair, keyed by ApplicationUser.Id on both sides (not
/// Profile.Id) since a connection is between accounts. The FE's viewer-relative
/// RelationshipStatus ("sent" for the requester vs "pending" for the target on the same row)
/// is derived by ProfileService by comparing this row's RequesterUserId to the viewer.
public class ProfileConnectionRequest
{
    /// Once a target has declined the same requester this many times, the requester is
    /// blocked from sending that target another request — see ProfileService.SendConnectionRequestAsync.
    /// 3 = the first request plus 2 re-requests after declines.
    public const int MaxDeclinesBeforeBlocked = 3;

    /// The message every request carries. Requests don't take a custom message yet, so it is
    /// not stored per row — the response layer attaches it.
    public const string DefaultMessage =
        "Hello! I came across your profile and would like to connect. I look forward to hearing from you.";

    public Guid Id { get; private set; }
    public Guid RequesterUserId { get; private set; }
    public Guid TargetUserId { get; private set; }
    public ConnectionStatus Status { get; private set; }
    public int DeclineCount { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    /// When the target first opened the requester's full profile while this request was
    /// pending. Drives the one-off "your profile was viewed" notification; cleared on resend.
    public DateTime? TargetViewedProfileAt { get; private set; }

    /// Optimistic-concurrency token: a fresh value on every change, so two simultaneous
    /// changes to the same request can't both be saved. The second save fails with
    /// DbUpdateConcurrencyException instead of, for example, a request being both accepted
    /// and declined (and the requester told both).
    public Guid Version { get; private set; }

    public bool IsBlocked => DeclineCount >= MaxDeclinesBeforeBlocked;

    /// Only a request that is still waiting on the target can be accepted or declined —
    /// otherwise a repeat call could flip an accepted connection to declined, or count the
    /// same decline twice and wrongly block the requester.
    public bool IsPending => Status == ConnectionStatus.Sent;

    private ProfileConnectionRequest()
    {
    }

    public static ProfileConnectionRequest Create(Guid requesterUserId, Guid targetUserId)
    {
        var now = DateTime.UtcNow;
        return new ProfileConnectionRequest
        {
            Id = Guid.NewGuid(),
            RequesterUserId = requesterUserId,
            TargetUserId = targetUserId,
            Status = ConnectionStatus.Sent,
            DeclineCount = 0,
            CreatedAt = now,
            UpdatedAt = now,
            Version = Guid.NewGuid()
        };
    }

    public void Accept()
    {
        Status = ConnectionStatus.Accepted;
        Touch(DateTime.UtcNow);
    }

    public void Decline()
    {
        Status = ConnectionStatus.Declined;
        DeclineCount++;
        Touch(DateTime.UtcNow);
    }

    /// Re-sends a previously declined request as a fresh "Sent" one, reusing the same row (a
    /// unique index on RequesterUserId/TargetUserId allows only one row per pair) so
    /// DeclineCount carries over across resends. Callers must check IsBlocked first.
    public void Resend()
    {
        var now = DateTime.UtcNow;
        Status = ConnectionStatus.Sent;
        // CreatedAt is the "sent at" date the request lists show and sort by, so a resend
        // counts as a new request rather than keeping the original send date.
        CreatedAt = now;
        TargetViewedProfileAt = null;
        Touch(now);
    }

    /// Records that the target opened the requester's profile. Returns false when that was
    /// already recorded for the current send, or the request is no longer pending, so the
    /// requester is notified at most once per request.
    public bool MarkViewedByTarget()
    {
        if (!IsPending || TargetViewedProfileAt is not null)
        {
            return false;
        }

        TargetViewedProfileAt = DateTime.UtcNow;
        Touch(TargetViewedProfileAt.Value);
        return true;
    }

    /// Withdraws a resent request that was declined before, putting it back to Declined.
    /// The row is kept rather than deleted so DeclineCount survives — deleting it would let a
    /// requester cancel and resend to wipe the count and get around the block.
    public void Withdraw()
    {
        Status = ConnectionStatus.Declined;
        Touch(DateTime.UtcNow);
    }

    private void Touch(DateTime now)
    {
        UpdatedAt = now;
        Version = Guid.NewGuid();
    }
}
