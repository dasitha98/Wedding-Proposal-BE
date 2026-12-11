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

    /// Records the free promotion as an ordinary paid payment (amount 0) with a Gold period
    /// from now until endsAt, then re-syncs Gold. Callers check the member may claim it.
    Task<Subscription> GrantPromotionAsync(Guid userId, DateTime endsAt, string currency);

    Task<Result<Subscription>> CancelAsync(Guid subscriptionId, Guid adminUserId, string? note);

    /// Expires periods that have run out and re-syncs Gold for the members affected
    /// (including anyone whose next, already-paid period has just begun). Returns how many
    /// members' Gold status changed.
    Task<int> RefreshAsync(DateTime now, CancellationToken cancellationToken = default);

    /// Re-syncs Gold for these members after their periods were edited directly (the
    /// super-admin database pages).
    Task SyncMembersAsync(IEnumerable<Guid> userIds);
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

    /// The free-Gold promotion: whether it's open, and whether this member (if signed in) can claim it.
    Task<PromotionResponse> GetPromotionAsync(Guid? userId);

    /// Claims the free-Gold promotion for the member and returns their updated membership.
    Task<Result<MySubscriptionResponse>> ClaimPromotionAsync(Guid userId);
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
