using System.Globalization;
using Wedding_Proposal_BE.Features.Notification.InAppNotification.Application.Interfaces;
using Wedding_Proposal_BE.Features.Notification.InAppNotification.Domain.Entities;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Entities;

namespace Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.Services;

/// Tells a member in-app when their payment is decided. The decision is already saved, so a
/// failure here is logged and never undoes it.
public class PaymentNotifier
{
    private readonly IInAppNotificationService _notifications;
    private readonly ILogger<PaymentNotifier> _logger;

    public PaymentNotifier(IInAppNotificationService notifications, ILogger<PaymentNotifier> logger)
    {
        _notifications = notifications;
        _logger = logger;
    }

    public Task ApprovedAsync(Payment payment, Subscription subscription) =>
        SendAsync(payment, NotificationType.PaymentApproved,
            "Gold membership activated",
            $"Your payment {payment.OrderReference} was confirmed. Enjoy Gold until {subscription.EndsAt.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}.");

    public Task PromotionAsync(Payment payment, Subscription subscription) =>
        SendAsync(payment, NotificationType.PaymentApproved,
            "Free Gold activated",
            $"Our launch gift to you: enjoy Gold free until {subscription.EndsAt.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}.");

    public Task RejectedAsync(Payment payment) =>
        SendAsync(payment, NotificationType.PaymentRejected,
            "Payment could not be confirmed",
            payment.RejectionReason is { } reason
                ? $"We couldn't confirm payment {payment.OrderReference}: {reason}"
                : $"We couldn't confirm payment {payment.OrderReference}. Please check your slip and try again.");

    private async Task SendAsync(Payment payment, NotificationType type, string title, string body)
    {
        try
        {
            await _notifications.AddAsync(payment.UserId, type, title, body, relatedProfileId: null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to notify user {UserId} about payment {OrderReference}", payment.UserId, payment.OrderReference);
        }
    }
}
