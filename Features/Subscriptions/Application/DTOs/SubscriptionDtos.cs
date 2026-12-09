using Wedding_Proposal_BE.Features.Subscriptions.Domain.Enums;

namespace Wedding_Proposal_BE.Features.Subscriptions.Application.DTOs;

public record SubscriptionPlanResponse(
    string Code,
    string Name,
    int Months,
    decimal Price,
    string Currency,
    PricingRegion Region,
    bool IsMostPopular);

public record SubscriptionResponse(
    Guid Id,
    string PlanCode,
    int Months,
    DateTime StartsAt,
    DateTime EndsAt,
    SubscriptionStatus Status,
    SubscriptionSource Source);

/// SlipUrl: a signed link to the uploaded slip, valid for a few minutes (null when none).
/// IsAwaitingReview: the slip is in and our team hasn't decided yet.
/// RejectionReason: set when an admin rejected the payment.
public record PaymentResponse(
    Guid Id,
    string OrderReference,
    string PlanCode,
    int Months,
    decimal Amount,
    string Currency,
    PaymentStatus Status,
    PaymentMethod Method,
    string Gateway,
    DateTime CreatedAt,
    DateTime? PaidAt,
    string? SlipUrl,
    string? SlipFileName,
    string? SlipContentType,
    DateTime? SlipUploadedAt,
    bool IsAwaitingReview,
    string? RejectionReason);

public record BankAccountResponse(
    string? BankName,
    string? AccountName,
    string? AccountNumber,
    string? Branch,
    string? SwiftCode);

/// One option in the payment-method picker. BankAccount is set for bank transfer;
/// MaxSlipBytes and AcceptedSlipTypes tell the app what slip it may upload.
public record PaymentMethodResponse(
    PaymentMethod Method,
    bool IsAvailable,
    BankAccountResponse? BankAccount,
    long? MaxSlipBytes,
    IReadOnlyList<string>? AcceptedSlipTypes);

/// The member's own membership at a glance.
/// PaidUntil: when Gold ends if nothing more is bought (covers back-to-back periods).
/// Current: the period in force now. Upcoming: periods already paid for that start later.
/// PendingPayment: a checkout still waiting to be paid, if any.
public record MySubscriptionResponse(
    bool IsPaid,
    DateTime? PaidUntil,
    SubscriptionResponse? Current,
    IReadOnlyList<SubscriptionResponse> Upcoming,
    PaymentResponse? PendingPayment);

public class CheckoutRequest
{
    public string PlanCode { get; set; } = string.Empty;

    /// Bank transfer unless the member picked another method.
    public PaymentMethod Method { get; set; } = PaymentMethod.BankTransfer;
}

/// What the app does next: open RedirectUrl (a hosted card page) when there is one,
/// otherwise show Instructions and BankAccount, then let the member upload the slip.
public record CheckoutResponse(
    PaymentResponse Payment,
    string? RedirectUrl,
    string? Instructions,
    BankAccountResponse? BankAccount);

/// The free-Gold promotion as the app shows it.
/// IsActive: the offer is open. EndsAt: when every promotional period ends.
/// IsClaimed: this member already took it. CanClaim: the button should be offered to them
/// (false for guests' claim state, after claiming, or when their Gold already lasts longer).
public record PromotionResponse(
    bool IsActive,
    DateTime? EndsAt,
    bool IsClaimed,
    bool CanClaim);

public class PlansRequest
{
    /// Overrides the region taken from the member's profile (and sets it for guests).
    public PricingRegion? Region { get; set; }
}
