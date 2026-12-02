namespace Wedding_Proposal_BE.Features.Auth.Application.Interfaces;

/// Why a one-time code is being sent. Each purpose gets its own subject and wording, which
/// both reads better and avoids the identical, generic messages spam filters penalise.
public enum OtpPurpose
{
    Registration,
    PasswordReset
}

/// Delivery abstraction for one-time codes (password-reset and registration-verification).
/// Callers depend only on this interface, never on a concrete transport — see
/// EmailOtpSender, which delegates to the Notification feature's IEmailSender.
public interface IOtpSender
{
    Task SendAsync(string email, string code, OtpPurpose purpose, TimeSpan validFor);
}
