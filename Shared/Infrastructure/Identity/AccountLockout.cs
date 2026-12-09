namespace Wedding_Proposal_BE.Shared.Infrastructure.Identity;

/// Identity's single LockoutEnd column carries two different things in this app:
///  - an admin suspension: LockoutEnd = DateTimeOffset.MaxValue (see AdminUserService), and
///  - a temporary brute-force lockout after repeated wrong passwords (minutes long).
/// They must be told apart: a suspension ends every session, whereas a lockout caused by
/// someone else guessing the password must not sign the real owner out of their devices.
public static class AccountLockout
{
    public static readonly TimeSpan FailedAttemptLockout = TimeSpan.FromMinutes(15);
    public const int MaxFailedAttempts = 5;

    public static bool IsSuspended(DateTimeOffset? lockoutEnd) =>
        lockoutEnd is { } end && end > DateTimeOffset.UtcNow.AddYears(1);

    public static bool IsSuspended(ApplicationUser user) => IsSuspended(user.LockoutEnd);
}
