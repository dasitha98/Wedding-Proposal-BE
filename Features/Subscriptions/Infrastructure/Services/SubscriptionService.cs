using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wedding_Proposal_BE.Features.Subscriptions.Application;
using Wedding_Proposal_BE.Features.Subscriptions.Application.DTOs;
using Wedding_Proposal_BE.Features.Subscriptions.Application.Interfaces;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Entities;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Enums;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.ValueObjects;
using Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.Options;
using Microsoft.Extensions.Options;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;
using Wedding_Proposal_BE.Shared.Infrastructure.Storage;

namespace Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.Services;

public class SubscriptionService : ISubscriptionService
{
    private readonly AppDbContext _dbContext;
    private readonly ISubscriptionPlanCatalog _plans;
    private readonly IReadOnlyList<IPaymentGateway> _gateways;
    private readonly IObjectStorageService _storage;
    private readonly PaymentSlipLinks _slipLinks;
    private readonly IMembershipService _membership;
    private readonly PromotionOptions _promotion;

    public SubscriptionService(
        AppDbContext dbContext,
        ISubscriptionPlanCatalog plans,
        IEnumerable<IPaymentGateway> gateways,
        IObjectStorageService storage,
        PaymentSlipLinks slipLinks,
        IMembershipService membership,
        IOptions<SubscriptionOptions> options)
    {
        _dbContext = dbContext;
        _plans = plans;
        _gateways = gateways.ToList();
        _storage = storage;
        _slipLinks = slipLinks;
        _membership = membership;
        _promotion = options.Value.Promotion;
    }

    public async Task<IReadOnlyList<SubscriptionPlanResponse>> GetPlansAsync(Guid? userId, PricingRegion? region)
    {
        var resolved = region ?? (userId is { } id ? await RegionOfAsync(id) : PricingRegion.International);
        return _plans.GetPlans(resolved).Select(ToResponse).ToList();
    }

    public IReadOnlyList<PaymentMethodResponse> GetPaymentMethods() =>
        _gateways.OrderBy(g => g.Method).Select(g => g.Describe()).ToList();

    public async Task<MySubscriptionResponse> GetMineAsync(Guid userId)
    {
        var now = DateTime.UtcNow;
        var periods = await _dbContext.Subscriptions
            .Where(s => s.UserId == userId && s.Status == SubscriptionStatus.Active && s.EndsAt > now)
            .OrderBy(s => s.StartsAt)
            .ToListAsync();

        var current = periods.FirstOrDefault(s => s.IsCurrentAt(now));
        var pending = await _dbContext.Payments
            .Where(p => p.UserId == userId && p.Status == PaymentStatus.Pending)
            .OrderByDescending(p => p.CreatedAt)
            .FirstOrDefaultAsync();

        // Paid follows Profile.IsGold, as everywhere else in the app (it also covers Gold set
        // by hand in the admin panel, which has no end date).
        var isPaid = await _dbContext.Profiles.Where(p => p.UserId == userId).Select(p => p.IsGold).FirstOrDefaultAsync();

        return new MySubscriptionResponse(
            isPaid,
            SubscriptionRules.PaidUntil(periods, now),
            current is null ? null : ToResponse(current),
            periods.Where(s => s.StartsAt > now).Select(ToResponse).ToList(),
            pending is null ? null : ToResponse(pending));
    }

    public async Task<IReadOnlyList<PaymentResponse>> GetMyPaymentsAsync(Guid userId) =>
        (await _dbContext.Payments.Where(p => p.UserId == userId).OrderByDescending(p => p.CreatedAt).ToListAsync())
        .Select(ToResponse)
        .ToList();

    public async Task<Result<CheckoutResponse>> CheckoutAsync(Guid userId, string planCode, PaymentMethod method)
    {
        var plan = _plans.Find(planCode, await RegionOfAsync(userId));
        if (plan is null)
        {
            return Result.Failure<CheckoutResponse>("That plan isn't available.", "PLAN_NOT_FOUND");
        }

        var gateway = _gateways.FirstOrDefault(g => g.Method == method);
        if (gateway is null || !gateway.IsAvailable)
        {
            return Result.Failure<CheckoutResponse>(
                "That payment method isn't available yet. Please choose another.", "PAYMENT_METHOD_UNAVAILABLE");
        }

        var pending = await PendingPaymentAsync(userId);
        if (pending is not null)
        {
            return await ResumeAsync(pending, plan, method);
        }

        var payment = Payment.Create(userId, plan.Code, plan.Months, plan.Price, plan.Currency, method, gateway.Name);
        _dbContext.Payments.Add(payment);
        try
        {
            await _dbContext.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // A simultaneous checkout (double tap) created the member's pending payment first.
            _dbContext.ChangeTracker.Clear();
            return await PendingPaymentAsync(userId) is { } winner
                ? await ResumeAsync(winner, plan, method)
                : Result.Failure<CheckoutResponse>("Checkout could not be started. Please try again.", "CHECKOUT_FAILED");
        }

        return Result.Success(await StartAsync(payment));
    }

    public async Task<Result<PaymentResponse>> CancelMyPaymentAsync(Guid userId, Guid paymentId)
    {
        var payment = await OwnPaymentAsync(userId, paymentId);
        if (payment is null)
        {
            return Result.Failure<PaymentResponse>("This payment could not be found.", "PAYMENT_NOT_FOUND");
        }

        if (!payment.IsPending)
        {
            return Result.Failure<PaymentResponse>("Only a payment that is still waiting can be cancelled.", "PAYMENT_NOT_PENDING");
        }

        payment.Cancel();
        try
        {
            await _dbContext.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            // It was confirmed (or rejected) at the same moment; that outcome stands.
            return Result.Failure<PaymentResponse>("Only a payment that is still waiting can be cancelled.", "PAYMENT_NOT_PENDING");
        }

        return Result.Success(ToResponse(payment));
    }

    public async Task<Result<PaymentResponse>> UploadSlipAsync(Guid userId, Guid paymentId, SlipUpload slip)
    {
        var payment = await OwnPaymentAsync(userId, paymentId);
        if (payment is null)
        {
            return Result.Failure<PaymentResponse>("This payment could not be found.", "PAYMENT_NOT_FOUND");
        }

        if (payment.Method != PaymentMethod.BankTransfer)
        {
            return Result.Failure<PaymentResponse>("A bank slip can only be added to a bank transfer.", "SLIP_NOT_ALLOWED");
        }

        if (!payment.IsPending)
        {
            return Result.Failure<PaymentResponse>("This payment has already been decided.", "PAYMENT_NOT_PENDING");
        }

        var maxBytes = _gateways.FirstOrDefault(g => g.Method == PaymentMethod.BankTransfer)?.Describe().MaxSlipBytes ?? 5 * 1024 * 1024;
        if (slip.Length <= 0)
        {
            return Result.Failure<PaymentResponse>("The uploaded file is empty.", "EMPTY_FILE");
        }

        if (slip.Length > maxBytes)
        {
            return Result.Failure<PaymentResponse>(
                $"Slips must be {maxBytes / (1024 * 1024)}MB or smaller.", "FILE_TOO_LARGE");
        }

        // Buffer it (at most a few MB) so the real type can be read from its first bytes.
        using var buffer = new MemoryStream();
        await slip.Content.CopyToAsync(buffer);
        var contentType = SlipRules.DetectContentType(buffer.GetBuffer().AsSpan(0, (int)Math.Min(buffer.Length, SlipRules.SniffLength)));
        if (contentType is null)
        {
            return Result.Failure<PaymentResponse>("Please upload a JPG, PNG or WebP photo, or a PDF.", "UNSUPPORTED_FILE_TYPE");
        }

        // A fresh key per upload, so a replaced slip never serves a cached old copy.
        var key = $"payment-slips/{userId}/{payment.Id}/{Guid.NewGuid()}{SlipRules.ExtensionFor(contentType)}";
        buffer.Position = 0;
        await _storage.UploadPrivateAsync(buffer, key, contentType);

        payment.AttachSlip(key, contentType, SlipRules.CleanFileName(slip.FileName));
        try
        {
            await _dbContext.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            // Confirmed, rejected or cancelled while the file was uploading.
            return Result.Failure<PaymentResponse>("This payment has already been decided.", "PAYMENT_NOT_PENDING");
        }

        return Result.Success(ToResponse(payment));
    }

    public async Task<PromotionResponse> GetPromotionAsync(Guid? userId)
    {
        var now = DateTime.UtcNow;
        var endsAt = _promotion.OpenUntil(now);
        if (endsAt is null)
        {
            return new PromotionResponse(false, null, false, false);
        }

        if (userId is not { } id)
        {
            return new PromotionResponse(true, endsAt, false, true);
        }

        var claimed = await HasClaimedPromotionAsync(id);
        var coveredBeyond = await PaidUntilAsync(id, now) >= endsAt;
        return new PromotionResponse(true, endsAt, claimed, !claimed && !coveredBeyond);
    }

    public async Task<Result<MySubscriptionResponse>> ClaimPromotionAsync(Guid userId)
    {
        var now = DateTime.UtcNow;
        if (_promotion.OpenUntil(now) is not { } endsAt)
        {
            return Result.Failure<MySubscriptionResponse>("This offer has ended.", "PROMOTION_ENDED");
        }

        if (await HasClaimedPromotionAsync(userId))
        {
            return Result.Failure<MySubscriptionResponse>("You've already claimed your free Gold.", "PROMOTION_ALREADY_CLAIMED");
        }

        if (await PaidUntilAsync(userId, now) >= endsAt)
        {
            return Result.Failure<MySubscriptionResponse>(
                "Your Gold membership already lasts beyond the end of this offer.", "PROMOTION_NOT_NEEDED");
        }

        // A checkout left open would keep showing as "waiting". One whose slip is with our team
        // is left for them to decide; one with no slip yet is no longer needed, so it is closed.
        var pending = await PendingPaymentAsync(userId);
        if (pending is { IsAwaitingReview: true })
        {
            return Result.Failure<MySubscriptionResponse>(
                "Your bank slip is being checked. Please claim the offer once it has been decided.", "PAYMENT_PENDING");
        }

        if (pending is not null)
        {
            pending.Cancel();
            await _dbContext.SaveChangesAsync();
        }

        var currency = _plans.GetPlans(await RegionOfAsync(userId)).FirstOrDefault()?.Currency ?? "USD";
        await _membership.GrantPromotionAsync(userId, endsAt, currency);
        return Result.Success(await GetMineAsync(userId));
    }

    private Task<bool> HasClaimedPromotionAsync(Guid userId) =>
        _dbContext.Payments.AnyAsync(p =>
            p.UserId == userId && p.PlanCode == SubscriptionRules.PromotionPlanCode && p.Status == PaymentStatus.Paid);

    private async Task<DateTime?> PaidUntilAsync(Guid userId, DateTime now) =>
        SubscriptionRules.PaidUntil(
            await _dbContext.Subscriptions
                .Where(s => s.UserId == userId && s.Status == SubscriptionStatus.Active && s.EndsAt > now)
                .ToListAsync(),
            now);

    /// The same plan and method again resumes that checkout (e.g. the member reopened the
    /// payment screen). Anything else must wait until the pending one is cancelled, so money
    /// already sent against the old order reference is never silently dropped.
    private async Task<Result<CheckoutResponse>> ResumeAsync(Payment pending, SubscriptionPlan plan, PaymentMethod method) =>
        pending.PlanCode == plan.Code && pending.Method == method
            ? Result.Success(await StartAsync(pending))
            : Result.Failure<CheckoutResponse>(
                $"You already have a payment waiting ({pending.OrderReference}). Cancel it before choosing another plan or payment method.",
                "PAYMENT_PENDING");

    private async Task<CheckoutResponse> StartAsync(Payment payment)
    {
        var gateway = _gateways.First(g => g.Method == payment.Method);
        var session = await gateway.StartCheckoutAsync(payment);
        if (session.GatewayReference is not null && session.GatewayReference != payment.GatewayReference)
        {
            payment.AttachGatewayReference(session.GatewayReference);
            await _dbContext.SaveChangesAsync();
        }

        return new CheckoutResponse(ToResponse(payment), session.RedirectUrl, session.Instructions, session.BankAccount);
    }

    // Another member's payment reads as "not found", so ids can't be probed.
    private Task<Payment?> OwnPaymentAsync(Guid userId, Guid paymentId) =>
        _dbContext.Payments.FirstOrDefaultAsync(p => p.Id == paymentId && p.UserId == userId);

    private Task<Payment?> PendingPaymentAsync(Guid userId) =>
        _dbContext.Payments.FirstOrDefaultAsync(p => p.UserId == userId && p.Status == PaymentStatus.Pending);

    private async Task<PricingRegion> RegionOfAsync(Guid userId) =>
        SubscriptionRules.RegionFor(await _dbContext.Profiles
            .Where(p => p.UserId == userId)
            .Select(p => p.Residency.Country)
            .FirstOrDefaultAsync());

    private static SubscriptionPlanResponse ToResponse(SubscriptionPlan p) =>
        new(p.Code, p.Name, p.Months, p.Price, p.Currency, p.Region, p.IsMostPopular);

    private static SubscriptionResponse ToResponse(Subscription s) =>
        new(s.Id, s.PlanCode, s.Months, s.StartsAt, s.EndsAt, s.Status, s.Source);

    private PaymentResponse ToResponse(Payment p) =>
        new(p.Id, p.OrderReference, p.PlanCode, p.Months, p.Amount, p.Currency, p.Status, p.Method, p.Gateway,
            p.CreatedAt, p.PaidAt, _slipLinks.UrlFor(p), p.SlipFileName, p.SlipContentType, p.SlipUploadedAt,
            p.IsAwaitingReview, p.RejectionReason);
}
