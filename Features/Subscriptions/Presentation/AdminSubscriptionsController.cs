using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wedding_Proposal_BE.Features.Admin.Application.DTOs;
using Wedding_Proposal_BE.Features.Admin.Presentation;
using Wedding_Proposal_BE.Features.Subscriptions.Application.DTOs;
using Wedding_Proposal_BE.Features.Subscriptions.Application.Interfaces;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Identity;

namespace Wedding_Proposal_BE.Features.Subscriptions.Presentation;

/// Admin management of Gold memberships and payments. Every change is written to the admin
/// audit log.
[ApiController]
[Route("api/admin/subscriptions")]
[Authorize(Roles = RoleNames.AdminAccess)]
[AdminAudited]
public class AdminSubscriptionsController : ControllerBase
{
    private readonly IAdminSubscriptionService _service;

    public AdminSubscriptionsController(IAdminSubscriptionService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] AdminSubscriptionListRequest request) =>
        Ok(ApiResponse<AdminPagedResponse<AdminSubscriptionDto>>.Ok(await _service.ListSubscriptionsAsync(request)));

    [HttpGet("payments")]
    public async Task<IActionResult> ListPayments([FromQuery] AdminPaymentListRequest request) =>
        Ok(ApiResponse<AdminPagedResponse<AdminPaymentDto>>.Ok(await _service.ListPaymentsAsync(request)));

    /// Gives a member Gold for N months (added after any time they already have).
    [HttpPost("grant")]
    public async Task<IActionResult> Grant([FromBody] AdminGrantSubscriptionRequest request)
    {
        var result = await _service.GrantAsync(CurrentUserId, request);
        return result.IsSuccess
            ? Ok(ApiResponse<AdminSubscriptionDto>.Ok(result.Value))
            : StatusFor(result.ErrorCode, ApiResponse<AdminSubscriptionDto>.Fail(result.Error!, result.ErrorCode));
    }

    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, [FromBody] AdminCancelSubscriptionRequest request)
    {
        var result = await _service.CancelSubscriptionAsync(CurrentUserId, id, request);
        return result.IsSuccess
            ? Ok(ApiResponse<AdminSubscriptionDto>.Ok(result.Value))
            : StatusFor(result.ErrorCode, ApiResponse<AdminSubscriptionDto>.Fail(result.Error!, result.ErrorCode));
    }

    /// Confirms a pending (manual) payment: the money arrived, so Gold is activated.
    [HttpPost("payments/{id:guid}/confirm")]
    public async Task<IActionResult> ConfirmPayment(Guid id, [FromBody] AdminConfirmPaymentRequest request)
    {
        var result = await _service.ConfirmPaymentAsync(CurrentUserId, id, request);
        return result.IsSuccess
            ? Ok(ApiResponse<AdminPaymentDto>.Ok(result.Value))
            : StatusFor(result.ErrorCode, ApiResponse<AdminPaymentDto>.Fail(result.Error!, result.ErrorCode));
    }

    /// Marks a pending payment failed (e.g. the money never arrived).
    [HttpPost("payments/{id:guid}/reject")]
    public async Task<IActionResult> RejectPayment(Guid id, [FromBody] AdminRejectPaymentRequest request)
    {
        var result = await _service.RejectPaymentAsync(id, request);
        return result.IsSuccess
            ? Ok(ApiResponse<AdminPaymentDto>.Ok(result.Value))
            : StatusFor(result.ErrorCode, ApiResponse<AdminPaymentDto>.Fail(result.Error!, result.ErrorCode));
    }

    private IActionResult StatusFor(string? errorCode, object body) => errorCode switch
    {
        "PAYMENT_NOT_FOUND" or "SUBSCRIPTION_NOT_FOUND" or "USER_NOT_FOUND" => NotFound(body),
        "PAYMENT_NOT_PENDING" or "SUBSCRIPTION_NOT_ACTIVE" => Conflict(body),
        _ => BadRequest(body)
    };

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
