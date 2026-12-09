using Wedding_Proposal_BE.Features.Notification.InAppNotification.Application.DTOs;
using Wedding_Proposal_BE.Features.Notification.InAppNotification.Domain.Entities;
using Wedding_Proposal_BE.Shared.Common;

namespace Wedding_Proposal_BE.Features.Notification.InAppNotification.Application.Interfaces;

/// A member's in-app notification feed. Other features write to it through AddAsync; the
/// feed itself is read through NotificationsController.
public interface IInAppNotificationService
{
    Task AddAsync(Guid userId, NotificationType type, string title, string body, Guid? relatedProfileId);

    Task<NotificationPageResponse> GetPageAsync(Guid userId, Guid? before, int limit);

    Task<int> GetUnreadCountAsync(Guid userId);

    Task<Result> MarkReadAsync(Guid userId, Guid notificationId);

    Task MarkAllReadAsync(Guid userId);
}
