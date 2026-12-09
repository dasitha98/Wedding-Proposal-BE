using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Features.Notification.InAppNotification.Application.DTOs;
using Wedding_Proposal_BE.Features.Notification.InAppNotification.Application.Interfaces;
using Wedding_Proposal_BE.Features.Notification.InAppNotification.Domain.Entities;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;

namespace Wedding_Proposal_BE.Features.Notification.InAppNotification.Infrastructure.Services;

public class InAppNotificationService : IInAppNotificationService
{
    public const int DefaultPageSize = 30;
    public const int MaxPageSize = 100;

    private readonly AppDbContext _dbContext;

    public InAppNotificationService(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task AddAsync(Guid userId, NotificationType type, string title, string body, Guid? relatedProfileId)
    {
        _dbContext.UserNotifications.Add(UserNotification.Create(
            userId, type, Truncate(title, UserNotification.MaxTitleLength), Truncate(body, UserNotification.MaxBodyLength), relatedProfileId));
        await _dbContext.SaveChangesAsync();
    }

    public async Task<NotificationPageResponse> GetPageAsync(Guid userId, Guid? before, int limit)
    {
        limit = limit <= 0 ? DefaultPageSize : Math.Min(limit, MaxPageSize);

        var query = _dbContext.UserNotifications.Where(n => n.UserId == userId);
        if (before is { } cursorId)
        {
            var cursor = await query.Where(n => n.Id == cursorId).Select(n => (DateTime?)n.CreatedAt).FirstOrDefaultAsync();
            if (cursor is not null)
            {
                query = query.Where(n => n.CreatedAt < cursor.Value);
            }
        }

        var page = await query.OrderByDescending(n => n.CreatedAt).Take(limit + 1).ToListAsync();
        var hasMore = page.Count > limit;
        var items = page.Take(limit).Select(ToResponse).ToList();

        return new NotificationPageResponse(items, hasMore, await GetUnreadCountAsync(userId));
    }

    public Task<int> GetUnreadCountAsync(Guid userId) =>
        _dbContext.UserNotifications.CountAsync(n => n.UserId == userId && !n.IsRead);

    public async Task<Result> MarkReadAsync(Guid userId, Guid notificationId)
    {
        // Scoped to the caller, so another member's notification reads as "not found".
        var notification = await _dbContext.UserNotifications
            .FirstOrDefaultAsync(n => n.Id == notificationId && n.UserId == userId);
        if (notification is null)
        {
            return Result.Failure("This notification could not be found.", "NOTIFICATION_NOT_FOUND");
        }

        notification.MarkRead();
        await _dbContext.SaveChangesAsync();
        return Result.Success();
    }

    public async Task MarkAllReadAsync(Guid userId)
    {
        // Load-and-modify rather than ExecuteUpdate so it also runs on the InMemory provider.
        var unread = await _dbContext.UserNotifications.Where(n => n.UserId == userId && !n.IsRead).ToListAsync();
        foreach (var notification in unread)
        {
            notification.MarkRead();
        }

        await _dbContext.SaveChangesAsync();
    }

    private static NotificationResponse ToResponse(UserNotification n) =>
        new(n.Id, n.Type, n.Title, n.Body, n.RelatedProfileId, n.IsRead, n.CreatedAt);

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
