using System.Net;
using Microsoft.Extensions.Options;
using Wedding_Proposal_BE.Features.Auth.Application.Interfaces;
using Wedding_Proposal_BE.Features.Notification.EmailNotification.Application.Interfaces;
using Wedding_Proposal_BE.Features.Notification.EmailNotification.Infrastructure.Options;

namespace Wedding_Proposal_BE.Features.Auth.Infrastructure.Services;

/// Formats OTP codes as an email and delegates delivery to the Notification feature's
/// IEmailSender (SendPulse, as configured in NotificationServiceRegistration).
///
/// Deliverability notes: the message is a well-formed multipart (text + HTML) email with a
/// purpose-specific subject, the brand name, and a short explanation of why the recipient got
/// it. Short, generic, HTML-only messages ("Your verification code") score badly with Gmail
/// and Outlook spam filters. Domain authentication (SPF/DKIM/DMARC) must still be set up in DNS.
public class EmailOtpSender : IOtpSender
{
    private readonly IEmailSender _emailSender;
    private readonly string _brand;

    public EmailOtpSender(IEmailSender emailSender, IOptions<SendPulseOptions> options)
    {
        _emailSender = emailSender;
        _brand = string.IsNullOrWhiteSpace(options.Value.FromName) ? "Wedding Proposal" : options.Value.FromName;
    }

    public Task SendAsync(string email, string code, OtpPurpose purpose, TimeSpan validFor)
    {
        var minutes = Math.Max(1, (int)Math.Round(validFor.TotalMinutes));

        var (subject, heading, reason) = purpose switch
        {
            OtpPurpose.Registration => (
                $"{_brand} - confirm your email address",
                "Confirm your email address",
                $"Thanks for signing up for {_brand}. Enter the code below in the app to confirm your email address and finish creating your account."),
            OtpPurpose.PasswordReset => (
                $"{_brand} - password reset code",
                "Reset your password",
                $"We received a request to reset the password for your {_brand} account. Enter the code below in the app to choose a new password."),
            _ => throw new ArgumentOutOfRangeException(nameof(purpose), purpose, null)
        };

        var ignoreNote = purpose == OtpPurpose.Registration
            ? $"If you didn't create a {_brand} account, you can safely ignore this email."
            : "If you didn't request a password reset, you can safely ignore this email. Your password will not change.";

        var text =
            $"{heading}\n\n" +
            $"{reason}\n\n" +
            $"Your code: {code}\n\n" +
            $"This code expires in {minutes} minutes. Never share it with anyone - {_brand} staff will never ask for it.\n\n" +
            $"{ignoreNote}\n\n" +
            $"- The {_brand} team";

        var html = BuildHtml(heading, reason, code, minutes, ignoreNote);

        return _emailSender.SendAsync(email, subject, text, html);
    }

    private string BuildHtml(string heading, string reason, string code, int minutes, string ignoreNote)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        var brand = E(_brand);

        return $"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{E(heading)}</title>
            </head>
            <body style="margin:0;padding:0;background-color:#f4f4f5;font-family:Arial,Helvetica,sans-serif;color:#18181b;">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background-color:#f4f4f5;padding:24px 0;">
            <tr><td align="center">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:480px;background-color:#ffffff;border-radius:8px;padding:32px;">
            <tr><td style="font-size:18px;font-weight:bold;padding-bottom:16px;">{brand}</td></tr>
            <tr><td style="font-size:20px;font-weight:bold;padding-bottom:12px;">{E(heading)}</td></tr>
            <tr><td style="font-size:15px;line-height:22px;padding-bottom:20px;">{E(reason)}</td></tr>
            <tr><td align="center" style="padding-bottom:20px;">
            <div style="display:inline-block;font-size:30px;letter-spacing:8px;font-weight:bold;background-color:#f4f4f5;border-radius:6px;padding:12px 20px;">{E(code)}</div>
            </td></tr>
            <tr><td style="font-size:14px;line-height:20px;color:#52525b;padding-bottom:12px;">This code expires in {minutes} minutes. Never share it with anyone &mdash; {brand} staff will never ask for it.</td></tr>
            <tr><td style="font-size:14px;line-height:20px;color:#52525b;padding-bottom:20px;">{E(ignoreNote)}</td></tr>
            <tr><td style="font-size:14px;color:#52525b;">&mdash; The {brand} team</td></tr>
            </table>
            </td></tr>
            </table>
            </body>
            </html>
            """;
    }
}
