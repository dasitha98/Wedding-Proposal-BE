using Wedding_Proposal_BE.Features.Admin.Application.DTOs;
using Wedding_Proposal_BE.Features.Subscriptions.Application.DTOs;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Entities;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Enums;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.ValueObjects;
using Wedding_Proposal_BE.Shared.Common;

namespace Wedding_Proposal_BE.Features.Subscriptions.Application.Interfaces;

/// The Gold plans on offer, per pricing region.
public interface ISubscriptionPlanCatalog
{
    IReadOnlyList<SubscriptionPlan> GetPlans(PricingRegion region);
    SubscriptionPlan? Find(string planCode, PricingRegion region);
}

/// What a gateway returns when checkout starts.
/// RedirectUrl: a hosted payment page to send the member to (card gateways).
/// Instructions: text to show the member instead (or as well).
/// GatewayReference: the gateway's own id for this checkout, if it issues one.
/// BankAccount: where to transfer the money (bank-transfer gateway only).
public record CheckoutSession(
    string? RedirectUrl,
    string? Instructions,
    string? GatewayReference,
    BankAccountResponse? BankAccount = null);

/// A way to pay. There is one gateway per PaymentMethod; checkout, the method picker and
/// the rest of the flow are shared, so adding a provider means adding a gateway here.
/// Gateways only start checkout: when money is confirmed (a provider's server notification,
/// or an admin checking a bank slip), call IMembershipService.ActivateFromPaymentAsync.
public interface IPaymentGateway
{
    /// Stored on each Payment, e.g. "bank-transfer" or "payhere".
    string Name { get; }

    PaymentMethod Method { get; }

    /// False while the method is switched off or not yet set up; checkout then refuses it.
    bool IsAvailable { get; }

    /// What the method picker shows for this method.
    PaymentMethodResponse Describe();

    Task<CheckoutSession> StartCheckoutAsync(Payment payment, CancellationToken cancellationToken = default);
}

/// A bank slip as received from the member, before any checks.
public record SlipUpload(Stream Content, long Length, string? ContentType, string? FileName);

/// The one place membership changes: turns payments and grants into subscription periods,
/// ends them, and keeps Profile.IsGold in step so the rest of the app sees the change.
public interface IMembershipService
{
    /// Marks a pending payment paid and adds the period it bought. Safe against being called
    /// twice for the same payment (e.g. a repeated gateway notification): the second call
    /// fails with PAYMENT_NOT_PENDING and changes nothing.
    Task<Result<Subscription>> ActivateFromPaymentAsync(Guid paymentId, string? reference, Guid? confirmedByUserId, string? note);

    Task<Result<Subscription>> GrantAsync(Guid userId, int months, Guid adminUserId, string? note);

    Task<Result<Subscription>> CancelAsync(Guid subscriptionId, Guid adminUserId, string? note);

    /// Expires periods that have run out and re-syncs Gold for the members affected
    /// (including anyone whose next, already-paid period has just begun). Returns how many
    /// members' Gold status changed.
    Task<int> RefreshAsync(DateTime now, CancellationToken cancellationToken = default);
}

/// A member's own plans, membership and payments.
public interface ISubscriptionService
{
    Task<IReadOnlyList<SubscriptionPlanResponse>> GetPlansAsync(Guid? userId, PricingRegion? region);
    Task<MySubscriptionResponse> GetMineAsync(Guid userId);
    Task<IReadOnlyList<PaymentResponse>> GetMyPaymentsAsync(Guid userId);
    IReadOnlyList<PaymentMethodResponse> GetPaymentMethods();
    Task<Result<CheckoutResponse>> CheckoutAsync(Guid userId, string planCode, PaymentMethod method);
    Task<Result<PaymentResponse>> CancelMyPaymentAsync(Guid userId, Guid paymentId);

    /// Adds (or replaces) the bank slip on the member's own pending bank-transfer payment.
    Task<Result<PaymentResponse>> UploadSlipAsync(Guid userId, Guid paymentId, SlipUpload slip);
}

public interface IAdminSubscriptionService
{
    Task<AdminPagedResponse<AdminSubscriptionDto>> ListSubscriptionsAsync(AdminSubscriptionListRequest request);
    Task<AdminPagedResponse<AdminPaymentDto>> ListPaymentsAsync(AdminPaymentListRequest request);
    Task<Result<AdminPaymentDto>> ConfirmPaymentAsync(Guid adminUserId, Guid paymentId, AdminConfirmPaymentRequest request);
    Task<Result<AdminPaymentDto>> RejectPaymentAsync(Guid paymentId, AdminRejectPaymentRequest request);
    Task<Result<AdminSubscriptionDto>> GrantAsync(Guid adminUserId, AdminGrantSubscriptionRequest request);
    Task<Result<AdminSubscriptionDto>> CancelSubscriptionAsync(Guid adminUserId, Guid subscriptionId, AdminCancelSubscriptionRequest request);
}
