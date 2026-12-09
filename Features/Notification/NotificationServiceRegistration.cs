using Wedding_Proposal_BE.Features.Notification.EmailNotification.Application.Interfaces;
using Wedding_Proposal_BE.Features.Notification.EmailNotification.Infrastructure.Options;
using Wedding_Proposal_BE.Features.Notification.EmailNotification.Infrastructure.Services;
using Wedding_Proposal_BE.Features.Notification.InAppNotification.Application.Interfaces;
using Wedding_Proposal_BE.Features.Notification.InAppNotification.Infrastructure.Services;
using Wedding_Proposal_BE.Features.Notification.PushNotification.Application.Interfaces;
using Wedding_Proposal_BE.Features.Notification.PushNotification.Infrastructure.Services;
using Wedding_Proposal_BE.Features.Notification.SmsNotification.Application.Interfaces;
using Wedding_Proposal_BE.Features.Notification.SmsNotification.Infrastructure.Services;

namespace Wedding_Proposal_BE.Features.Notification;

/// Registers everything the Notification feature owns: email, SMS, and push delivery. Other
/// features (e.g. Auth's OTP flows) depend only on IEmailSender/ISmsSender/IPushSender, never
/// on a concrete transport.
public static class NotificationServiceRegistration
{
    private static readonly HashSet<string> FreeMailDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "gmail.com", "googlemail.com", "yahoo.com", "outlook.com", "hotmail.com",
        "live.com", "icloud.com", "aol.com", "proton.me", "protonmail.com"
    };

    public static IServiceCollection AddNotificationFeature(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<SendPulseOptions>(configuration.GetSection(SendPulseOptions.SectionName));

        var sendPulseOptions = configuration.GetSection(SendPulseOptions.SectionName).Get<SendPulseOptions>();
        if (string.IsNullOrWhiteSpace(sendPulseOptions?.ClientId)
            || string.IsNullOrWhiteSpace(sendPulseOptions.ClientSecret)
            || string.IsNullOrWhiteSpace(sendPulseOptions.FromEmail))
        {
            throw new InvalidOperationException(
                "SendPulse:ClientId, SendPulse:ClientSecret and SendPulse:FromEmail must be configured.");
        }

        // Sending "from" a free-mail address (gmail.com, yahoo.com, ...) through a third-party
        // provider fails that domain's DMARC policy, so Gmail/Outlook put the mail in spam or
        // reject it. FromEmail must be on a domain you own with SPF/DKIM/DMARC set up.
        var fromDomain = sendPulseOptions.FromEmail.Split('@').LastOrDefault()?.Trim().ToLowerInvariant();
        if (fromDomain is not null && FreeMailDomains.Contains(fromDomain))
        {
            Console.Error.WriteLine(
                $"WARNING: SendPulse:FromEmail uses the free-mail domain '{fromDomain}'. " +
                "Emails will likely land in spam. Use an address on your own authenticated domain.");
        }

        services.AddSingleton<SendPulseTokenCache>();
        services.AddHttpClient<IEmailSender, SendPulseEmailSender>(client =>
        {
            client.BaseAddress = new Uri(sendPulseOptions.ApiBaseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(30);
        });

        // No SMS/push providers are configured yet — logging stubs keep the app runnable end
        // to end. Swap these for real providers (e.g. Twilio, Firebase Cloud Messaging) here
        // once credentials exist.
        services.AddScoped<ISmsSender, LoggingSmsSender>();
        services.AddScoped<IPushSender, LoggingPushSender>();

        services.AddScoped<IInAppNotificationService, InAppNotificationService>();

        return services;
    }
}
