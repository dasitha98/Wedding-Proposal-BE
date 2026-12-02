namespace Wedding_Proposal_BE.Features.Notification.EmailNotification.Application.Interfaces;

/// Generic email delivery abstraction. Any feature that needs to send an email (OTPs today,
/// future notifications) depends on this instead of a concrete transport.
public interface IEmailSender
{
    /// Sends a multipart email. <paramref name="textBody"/> is always sent as the plain-text
    /// part; when <paramref name="htmlBody"/> is null an HTML part is generated from it.
    Task SendAsync(string toEmail, string subject, string textBody, string? htmlBody = null);
}
