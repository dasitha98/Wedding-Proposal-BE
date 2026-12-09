namespace Wedding_Proposal_BE.Features.Auth.Domain.Entities;

/// Encapsulates refresh-token lifecycle behavior (rotation/revocation) instead of exposing
/// public setters that would let callers mutate state without going through invariants.
public class RefreshToken
{
    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string Token { get; private set; } = string.Empty;
    public DateTime ExpiresAt { get; private set; }
    public DateTime CreatedAt { get; private set; }
    /// When the user actually signed in. Carried over unchanged on every rotation, so a session
    /// kept alive by regular refreshes still ends once it reaches the maximum session age.
    public DateTime SessionStartedAt { get; private set; }
    public DateTime? RevokedAt { get; private set; }
    public string? ReplacedByToken { get; private set; }

    public bool IsExpired => DateTime.UtcNow >= ExpiresAt;
    public bool IsRevoked => RevokedAt is not null;
    public bool IsActive => !IsExpired && !IsRevoked;

    private RefreshToken()
    {
    }

    /// A token for a brand-new session (sign-in).
    public static RefreshToken Issue(Guid userId, string token, TimeSpan lifetime, TimeSpan? maxSessionAge = null)
    {
        return Create(userId, token, lifetime, DateTime.UtcNow, maxSessionAge);
    }

    /// The replacement for this token on refresh: same session, so the same start time and
    /// never an expiry past SessionStartedAt + maxSessionAge.
    public RefreshToken IssueRotation(string token, TimeSpan lifetime, TimeSpan maxSessionAge)
    {
        return Create(UserId, token, lifetime, SessionStartedAt, maxSessionAge);
    }

    private static RefreshToken Create(Guid userId, string token, TimeSpan lifetime, DateTime sessionStartedAt, TimeSpan? maxSessionAge)
    {
        var now = DateTime.UtcNow;
        var expiresAt = now.Add(lifetime);
        if (maxSessionAge is { } max && sessionStartedAt.Add(max) < expiresAt)
        {
            expiresAt = sessionStartedAt.Add(max);
        }

        return new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Token = token,
            CreatedAt = now,
            SessionStartedAt = sessionStartedAt,
            ExpiresAt = expiresAt
        };
    }

    public void Revoke(string? replacedByToken = null)
    {
        if (IsRevoked)
        {
            return;
        }

        RevokedAt = DateTime.UtcNow;
        ReplacedByToken = replacedByToken;
    }
}
