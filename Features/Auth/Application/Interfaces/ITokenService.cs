using Wedding_Proposal_BE.Shared.Infrastructure.Identity;

namespace Wedding_Proposal_BE.Features.Auth.Application.Interfaces;

/// Narrow, purpose-specific interface (Interface Segregation) so consumers depend only
/// on token creation/validation, not on the whole auth surface. Also the Strategy Pattern
/// seam: a future opaque-token or session-token strategy can implement this without
/// callers changing. Wrapping an implementation with a logging/caching decorator is a
/// natural future extension of this interface (Decorator Pattern) — no changes needed here.
public interface ITokenService
{
    (string Token, DateTime ExpiresAt) CreateAccessToken(ApplicationUser user, IEnumerable<string> roles);

    string GenerateRefreshTokenValue();

    Guid? ValidateAccessTokenAndGetUserId(string accessToken);

    /// Short-lived, single-purpose token authorizing one password reset for the given email.
    /// Bound to the user's current security stamp, which a successful reset rotates — so the
    /// token stops working after its first use.
    string CreateResetToken(string email, string securityStamp, TimeSpan lifetime);

    /// Null when the token is malformed, expired, or not a reset token.
    (string Email, string SecurityStamp)? ValidateResetToken(string resetToken);
}
