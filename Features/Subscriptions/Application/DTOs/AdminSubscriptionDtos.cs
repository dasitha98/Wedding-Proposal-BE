using Wedding_Proposal_BE.Features.Admin.Application.DTOs;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Enums;

namespace Wedding_Proposal_BE.Features.Subscriptions.Application.DTOs;

public record AdminSubscriptionDto(
    Guid Id,
    Guid UserId,
    string? UserEmail,
    string? UserName,
    string PlanCode,
    int Months,
    DateTime StartsAt,
    DateTime EndsAt,
    SubscriptionStatus Status,
    SubscriptionSource Source,
    Guid? PaymentId,
    Guid? ChangedByUserId,
    string? Note,
    DateTime CreatedAt,
    DateTime? CancelledAt);

public record AdminPaymentDto(
    Guid Id,
    Guid UserId,
    string? UserEmail,
    string? UserName,
    string OrderReference,
    string PlanCode,
    int Months,
    decimal Amount,
    string Currency,
    PaymentStatus Status,
    PaymentMethod Method,
    string Gateway,
    string? GatewayReference,
    string? Note,
    Guid? SubscriptionId,
    Guid? ConfirmedByUserId,
    DateTime CreatedAt,
    DateTime? PaidAt,
    string? SlipUrl,
    string? SlipFileName,
    string? SlipContentType,
    DateTime? SlipUploadedAt,
    bool IsAwaitingReview,
    string? RejectionReason);

/// Search matches the member's email or name (and, for payments, the order reference).
public class AdminSubscriptionListRequest : AdminListRequest
{
    public SubscriptionStatus? Status { get; set; }
    public Guid? UserId { get; set; }
}

public class AdminPaymentListRequest : AdminListRequest
{
    public PaymentStatus? Status { get; set; }
    public PaymentMethod? Method { get; set; }
    public Guid? UserId { get; set; }

    /// True: only pending payments with a slip uploaded (the review queue, oldest first).
    public bool? AwaitingReview { get; set; }
}

/// Confirms a manual payment once the money has arrived (e.g. a bank transfer).
public class AdminConfirmPaymentRequest
{
    /// Bank or receipt reference, kept on the payment.
    public string? Reference { get; set; }
    public string? Note { get; set; }
}

public class AdminRejectPaymentRequest
{
    public string? Note { get; set; }
}

public class AdminGrantSubscriptionRequest
{
    public Guid UserId { get; set; }
    public int Months { get; set; }
    public string? Note { get; set; }
}

public class AdminCancelSubscriptionRequest
{
    public string? Note { get; set; }
}
