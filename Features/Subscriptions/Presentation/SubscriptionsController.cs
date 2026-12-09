using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wedding_Proposal_BE.Features.Subscriptions.Application.DTOs;
using Wedding_Proposal_BE.Features.Subscriptions.Application.Interfaces;
using Wedding_Proposal_BE.Shared.Common;

namespace Wedding_Proposal_BE.Features.Subscriptions.Presentation;

/// A member's Gold membership: plans, current status, checkout and payment history.
[ApiController]
[Route("api/subscriptions")]
[Authorize]
public class SubscriptionsController : ControllerBase
{
    private readonly ISubscriptionService _subscriptions;

    public SubscriptionsController(ISubscriptionService subscriptions)
    {
        _subscriptions = subscriptions;
    }

    /// Plans priced for the member's country (from their profile), or for ?region= when given.
    /// Open to guests, who see international prices unless they pass a region.
    [HttpGet("plans")]
    [AllowAnonymous]
    public async Task<IActionResult> GetPlans([FromQuery] PlansRequest request)
    {
        var plans = await _subscriptions.GetPlansAsync(CurrentUserIdOrNull, request.Region);
        return Ok(ApiResponse<IReadOnlyList<SubscriptionPlanResponse>>.Ok(plans));
    }

    /// The ways to pay, for the method picker: each with whether it's available now, and the
    /// account details and slip limits for bank transfer.
    [HttpGet("payment-methods")]
    [AllowAnonymous]
    public IActionResult GetPaymentMethods() =>
        Ok(ApiResponse<IReadOnlyList<PaymentMethodResponse>>.Ok(_subscriptions.GetPaymentMethods()));

    /// The free-Gold promotion: open or not, its end date, and (when signed in) whether the
    /// member can still claim it. Open to guests.
    [HttpGet("promotion")]
    [AllowAnonymous]
    public async Task<IActionResult> GetPromotion() =>
        Ok(ApiResponse<PromotionResponse>.Ok(await _subscriptions.GetPromotionAsync(CurrentUserIdOrNull)));

    /// Claims the free-Gold promotion: Gold starts now and runs until the promotion's end date.
    [HttpPost("promotion/claim")]
    public async Task<IActionResult> ClaimPromotion()
    {
        var result = await _subscriptions.ClaimPromotionAsync(CurrentUserId);
        return result.IsSuccess
            ? Ok(ApiResponse<MySubscriptionResponse>.Ok(result.Value))
            : StatusFor(result.ErrorCode, ApiResponse<MySubscriptionResponse>.Fail(result.Error!, result.ErrorCode));
    }

    [HttpGet("me")]
    public async Task<IActionResult> GetMine() =>
        Ok(ApiResponse<MySubscriptionResponse>.Ok(await _subscriptions.GetMineAsync(CurrentUserId)));

    [HttpGet("me/payments")]
    public async Task<IActionResult> GetMyPayments() =>
        Ok(ApiResponse<IReadOnlyList<PaymentResponse>>.Ok(await _subscriptions.GetMyPaymentsAsync(CurrentUserId)));

    [HttpPost("checkout")]
    public async Task<IActionResult> Checkout([FromBody] CheckoutRequest request)
    {
        var result = await _subscriptions.CheckoutAsync(CurrentUserId, request.PlanCode, request.Method);
        return result.IsSuccess
            ? Ok(ApiResponse<CheckoutResponse>.Ok(result.Value))
            : StatusFor(result.ErrorCode, ApiResponse<CheckoutResponse>.Fail(result.Error!, result.ErrorCode));
    }

    [HttpPost("me/payments/{id:guid}/cancel")]
    public async Task<IActionResult> CancelPayment(Guid id)
    {
        var result = await _subscriptions.CancelMyPaymentAsync(CurrentUserId, id);
        return result.IsSuccess
            ? Ok(ApiResponse<PaymentResponse>.Ok(result.Value))
            : StatusFor(result.ErrorCode, ApiResponse<PaymentResponse>.Fail(result.Error!, result.ErrorCode));
    }

    /// Uploads the bank slip (multipart form field "file": JPG, PNG, WebP or PDF) for the
    /// member's pending bank-transfer payment. Uploading again replaces it until it's reviewed.
    [HttpPost("me/payments/{id:guid}/slip")]
    [RequestSizeLimit(12 * 1024 * 1024)]
    public async Task<IActionResult> UploadSlip(Guid id, IFormFile? file)
    {
        if (file is null)
        {
            return BadRequest(ApiResponse<PaymentResponse>.Fail("Please attach your bank slip.", "EMPTY_FILE"));
        }

        await using var stream = file.OpenReadStream();
        var result = await _subscriptions.UploadSlipAsync(
            CurrentUserId, id, new SlipUpload(stream, file.Length, file.ContentType, file.FileName));
        return result.IsSuccess
            ? Ok(ApiResponse<PaymentResponse>.Ok(result.Value))
            : StatusFor(result.ErrorCode, ApiResponse<PaymentResponse>.Fail(result.Error!, result.ErrorCode));
    }

    private IActionResult StatusFor(string? errorCode, object body) => errorCode switch
    {
        "PAYMENT_NOT_FOUND" or "PLAN_NOT_FOUND" => NotFound(body),
        "PAYMENT_PENDING" or "PAYMENT_NOT_PENDING" or "PROMOTION_ALREADY_CLAIMED" or "PROMOTION_NOT_NEEDED" => Conflict(body),
        "FILE_TOO_LARGE" => StatusCode(StatusCodes.Status413PayloadTooLarge, body),
        _ => BadRequest(body)
    };

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private Guid? CurrentUserIdOrNull =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}
