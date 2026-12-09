namespace Wedding_Proposal_BE.Features.Notification.InAppNotification.Domain.Entities;

public enum NotificationType
{
    RequestReceived,
    RequestAccepted,
    RequestDeclined,
    ProfileViewed,
    /// A payment was confirmed and Gold is active (RelatedProfileId is null).
    PaymentApproved,
    /// An admin rejected a payment, e.g. an unreadable bank slip (RelatedProfileId is null).
    PaymentRejected
}

/// One entry in a member's in-app notification feed. Title/Body are stored as rendered
/// English text (also used for SMS); the app may localize by Type instead.
/// RelatedProfileId is the profile the notification is about, so tapping it can open it.
public class UserNotification
{
    public const int MaxTitleLength = 100;
    public const int MaxBodyLength = 500;

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public NotificationType Type { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string Body { get; private set; } = string.Empty;
    public Guid? RelatedProfileId { get; private set; }
    public bool IsRead { get; private set; }
    public DateTime CreatedAt { get; private set; }

    private UserNotification()
    {
    }

    public static UserNotification Create(Guid userId, NotificationType type, string title, string body, Guid? relatedProfileId) => new()
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        Type = type,
        Title = title,
        Body = body,
        RelatedProfileId = relatedProfileId,
        IsRead = false,
        CreatedAt = DateTime.UtcNow
    };

    public void MarkRead() => IsRead = true;
}
