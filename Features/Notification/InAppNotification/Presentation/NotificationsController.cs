using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wedding_Proposal_BE.Features.Notification.InAppNotification.Application.DTOs;
using Wedding_Proposal_BE.Features.Notification.InAppNotification.Application.Interfaces;
using Wedding_Proposal_BE.Shared.Common;

namespace Wedding_Proposal_BE.Features.Notification.InAppNotification.Presentation;

[ApiController]
[Route("api/notifications")]
[Authorize]
public class NotificationsController : ControllerBase
{
    private readonly IInAppNotificationService _notifications;

    public NotificationsController(IInAppNotificationService notifications)
    {
        _notifications = notifications;
    }

    [HttpGet]
    public async Task<IActionResult> GetPage([FromQuery] NotificationPageRequest page)
    {
        var result = await _notifications.GetPageAsync(CurrentUserId, page.Before, page.Limit);
        return Ok(ApiResponse<NotificationPageResponse>.Ok(result));
    }

    [HttpGet("unread-count")]
    public async Task<IActionResult> GetUnreadCount()
    {
        var count = await _notifications.GetUnreadCountAsync(CurrentUserId);
        return Ok(ApiResponse<UnreadCountResponse>.Ok(new UnreadCountResponse(count)));
    }

    [HttpPost("{id:guid}/read")]
    public async Task<IActionResult> MarkRead(Guid id)
    {
        var result = await _notifications.MarkReadAsync(CurrentUserId, id);
        return result.IsSuccess
            ? Ok(ApiResponse.Ok())
            : NotFound(ApiResponse.Fail(result.Error!, result.ErrorCode));
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> MarkAllRead()
    {
        await _notifications.MarkAllReadAsync(CurrentUserId);
        return Ok(ApiResponse.Ok());
    }

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
