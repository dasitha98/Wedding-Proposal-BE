using Wedding_Proposal_BE.Features.Notification.InAppNotification.Domain.Entities;

namespace Wedding_Proposal_BE.Features.Notification.InAppNotification.Application.DTOs;

public record NotificationResponse(
    Guid Id,
    NotificationType Type,
    string Title,
    string Body,
    Guid? RelatedProfileId,
    bool IsRead,
    DateTime CreatedAt);

/// Newest first. Pass the oldest loaded item's id as `before` for the next page while HasMore.
public record NotificationPageResponse(IReadOnlyList<NotificationResponse> Items, bool HasMore, int UnreadCount);

public record UnreadCountResponse(int UnreadCount);

public class NotificationPageRequest
{
    public Guid? Before { get; set; }
    public int Limit { get; set; } = 30;
}
