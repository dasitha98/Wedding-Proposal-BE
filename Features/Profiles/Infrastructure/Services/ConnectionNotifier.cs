using Wedding_Proposal_BE.Features.Notification.InAppNotification.Application.Interfaces;
using Wedding_Proposal_BE.Features.Notification.InAppNotification.Domain.Entities;
using Wedding_Proposal_BE.Features.Notification.SmsNotification.Application.Interfaces;
using Wedding_Proposal_BE.Features.Profiles.Application.Interfaces;
using Profile = Wedding_Proposal_BE.Features.Profiles.Domain.Entities.Profile;

namespace Wedding_Proposal_BE.Features.Profiles.Infrastructure.Services;

/// Channel rules (from the subscription use cases):
/// - Request received / accepted / declined: always in-app; also SMS when BOTH members are
///   paid (paid ↔ paid is the only pairing promised SMS for these events).
/// - Profile viewed: in-app and SMS to the requester.
/// - An unpaid requester's acceptance notice nudges them to subscribe, since the response
///   and contact stay locked for them until they do (see ProfileAccessPolicy).
/// SMS goes to the recipient's profile contact number and is skipped when there is none.
public class ConnectionNotifier : IConnectionNotifier
{
    public const string RequestReceivedTitle = "New request";
    public const string RequestReceivedBody = "You have received a new connection request.";
    public const string AcceptedTitle = "Request accepted";
    public const string AcceptedPaidBody = "Your request has been accepted. You are now connected with this profile.";
    public const string AcceptedUnpaidBody = "Your request has been accepted. Subscribe to view the response and contact this person.";
    public const string DeclinedTitle = "Request declined";
    public const string DeclinedBody = "Your request was declined.";
    public const string ProfileViewedTitle = "Profile viewed";
    public const string ProfileViewedBody = "Your profile was viewed by a person you sent a request to.";

    private readonly IInAppNotificationService _inApp;
    private readonly ISmsSender _sms;
    private readonly ILogger<ConnectionNotifier> _logger;

    public ConnectionNotifier(IInAppNotificationService inApp, ISmsSender sms, ILogger<ConnectionNotifier> logger)
    {
        _inApp = inApp;
        _sms = sms;
        _logger = logger;
    }

    public Task RequestReceivedAsync(Profile requester, Profile target) =>
        NotifyAsync(target, NotificationType.RequestReceived, RequestReceivedTitle, RequestReceivedBody,
            aboutProfileId: requester.Id, sendSms: requester.IsGold && target.IsGold);

    public Task RequestAcceptedAsync(Profile requester, Profile target) =>
        NotifyAsync(requester, NotificationType.RequestAccepted, AcceptedTitle,
            requester.IsGold ? AcceptedPaidBody : AcceptedUnpaidBody,
            aboutProfileId: target.Id, sendSms: requester.IsGold && target.IsGold);

    public Task RequestDeclinedAsync(Profile requester, Profile target) =>
        NotifyAsync(requester, NotificationType.RequestDeclined, DeclinedTitle, DeclinedBody,
            aboutProfileId: target.Id, sendSms: requester.IsGold && target.IsGold);

    public Task ProfileViewedAsync(Profile requester, Profile viewer) =>
        NotifyAsync(requester, NotificationType.ProfileViewed, ProfileViewedTitle, ProfileViewedBody,
            aboutProfileId: viewer.Id, sendSms: true);

    private async Task NotifyAsync(Profile recipient, NotificationType type, string title, string body, Guid aboutProfileId, bool sendSms)
    {
        try
        {
            await _inApp.AddAsync(recipient.UserId, type, title, body, aboutProfileId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not store {Type} notification for user {UserId}", type, recipient.UserId);
        }

        if (!sendSms || string.IsNullOrWhiteSpace(recipient.ContactPhoneNumber))
        {
            return;
        }

        try
        {
            await _sms.SendAsync(recipient.ContactPhoneNumber, body);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not send {Type} SMS to user {UserId}", type, recipient.UserId);
        }
    }
}
