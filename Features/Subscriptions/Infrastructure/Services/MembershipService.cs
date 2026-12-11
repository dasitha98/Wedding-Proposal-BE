using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Features.Subscriptions.Application;
using Wedding_Proposal_BE.Features.Subscriptions.Application.Interfaces;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Entities;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Enums;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;

namespace Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.Services;

/// Owns every membership change. The rest of the app decides "paid" from Profile.IsGold
/// (see Profiles' ConnectionRules), so after each change this re-syncs IsGold for the member:
/// true while an Active period covers now, false otherwise.
///
/// Gold set by hand in the admin panel, for members who have never had a subscription, is left
/// alone; once a member has subscription periods, those decide.
public class MembershipService : IMembershipService
{
    public const int MaxGrantMonths = 24;

    private readonly AppDbContext _dbContext;
    private readonly ILogger<MembershipService> _logger;
    private readonly PaymentNotifier _notifier;

    public MembershipService(AppDbContext dbContext, ILogger<MembershipService> logger, PaymentNotifier notifier)
    {
        _dbContext = dbContext;
        _logger = logger;
        _notifier = notifier;
    }

    public async Task<Result<Subscription>> ActivateFromPaymentAsync(Guid paymentId, string? reference, Guid? confirmedByUserId, string? note)
    {
        var payment = await _dbContext.Payments.FirstOrDefaultAsync(p => p.Id == paymentId);
        if (payment is null)
        {
            return Result.Failure<Subscription>("This payment could not be found.", "PAYMENT_NOT_FOUND");
        }

        if (!payment.IsPending)
        {
            return Result.Failure<Subscription>("This payment is no longer waiting to be confirmed.", "PAYMENT_NOT_PENDING");
        }

        var now = DateTime.UtcNow;
        var startsAt = SubscriptionRules.NextStartAt(await ActivePeriodsAsync(payment.UserId), now);
        var subscription = Subscription.FromPayment(payment.UserId, payment.PlanCode, payment.Months, startsAt, payment.Id);
        _dbContext.Subscriptions.Add(subscription);
        payment.MarkPaid(subscription.Id, reference, confirmedByUserId, note);

        try
        {
            await _dbContext.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            // Confirmed at the same moment by someone else (an admin double click, or a
            // repeated gateway notification). Theirs stands; this one changes nothing.
            _dbContext.ChangeTracker.Clear();
            return Result.Failure<Subscription>("This payment is no longer waiting to be confirmed.", "PAYMENT_NOT_PENDING");
        }

        await SyncGoldAsync([payment.UserId], now);
        _logger.LogInformation("Payment {OrderReference} activated Gold for user {UserId} until {EndsAt:u}",
            payment.OrderReference, payment.UserId, subscription.EndsAt);
        await _notifier.ApprovedAsync(payment, subscription);
        return Result.Success(subscription);
    }

    public async Task<Result<Subscription>> GrantAsync(Guid userId, int months, Guid adminUserId, string? note)
    {
        if (months is < 1 or > MaxGrantMonths)
        {
            return Result.Failure<Subscription>($"Grant between 1 and {MaxGrantMonths} months.", "VALIDATION_ERROR");
        }

        if (!await _dbContext.Users.AnyAsync(u => u.Id == userId))
        {
            return Result.Failure<Subscription>("This member could not be found.", "USER_NOT_FOUND");
        }

        var now = DateTime.UtcNow;
        var startsAt = SubscriptionRules.NextStartAt(await ActivePeriodsAsync(userId), now);
        var subscription = Subscription.Grant(userId, months, startsAt, adminUserId, note);
        _dbContext.Subscriptions.Add(subscription);
        await _dbContext.SaveChangesAsync();

        await SyncGoldAsync([userId], now);
        return Result.Success(subscription);
    }

    public async Task<Subscription> GrantPromotionAsync(Guid userId, DateTime endsAt, string currency)
    {
        // An ordinary payment record, so history, admin lists and the expiry job treat it like
        // any other: amount 0, already paid, its period ending on the promotion's end date.
        var now = DateTime.UtcNow;
        var months = SubscriptionRules.MonthsBetween(now, endsAt);
        var payment = Payment.Create(userId, SubscriptionRules.PromotionPlanCode, months, 0m, currency,
            PaymentMethod.BankTransfer, SubscriptionRules.PromotionGateway);
        const string note = "Free Gold promotion";
        var subscription = Subscription.FromPaymentUntil(userId, SubscriptionRules.PromotionPlanCode, months, now, endsAt, payment.Id, note);
        payment.MarkPaid(subscription.Id, reference: null, confirmedByUserId: null, note);

        _dbContext.Payments.Add(payment);
        _dbContext.Subscriptions.Add(subscription);
        await _dbContext.SaveChangesAsync();

        await SyncGoldAsync([userId], now);
        _logger.LogInformation("Promotion {OrderReference} gave user {UserId} free Gold until {EndsAt:u}",
            payment.OrderReference, userId, subscription.EndsAt);
        await _notifier.PromotionAsync(payment, subscription);
        return subscription;
    }

    public async Task<Result<Subscription>> CancelAsync(Guid subscriptionId, Guid adminUserId, string? note)
    {
        var subscription = await _dbContext.Subscriptions.FirstOrDefaultAsync(s => s.Id == subscriptionId);
        if (subscription is null)
        {
            return Result.Failure<Subscription>("This subscription could not be found.", "SUBSCRIPTION_NOT_FOUND");
        }

        if (subscription.Status != SubscriptionStatus.Active)
        {
            return Result.Failure<Subscription>("Only an active subscription can be cancelled.", "SUBSCRIPTION_NOT_ACTIVE");
        }

        // Periods queued after this one keep their dates; if this was the current period, the
        // member is unpaid until the next one starts. Cancelling doesn't refund the payment.
        subscription.Cancel(adminUserId, note);
        await _dbContext.SaveChangesAsync();

        await SyncGoldAsync([subscription.UserId], DateTime.UtcNow);
        return Result.Success(subscription);
    }

    public async Task<int> RefreshAsync(DateTime now, CancellationToken cancellationToken = default)
    {
        var ended = await _dbContext.Subscriptions
            .Where(s => s.Status == SubscriptionStatus.Active && s.EndsAt <= now)
            .ToListAsync(cancellationToken);
        foreach (var subscription in ended)
        {
            subscription.MarkExpired();
        }

        if (ended.Count > 0)
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        // Members whose period just ended, plus members with a period in force now (covers a
        // queued period that has just begun after a gap, e.g. following a cancellation).
        var currentUserIds = await _dbContext.Subscriptions
            .Where(s => s.Status == SubscriptionStatus.Active && s.StartsAt <= now && s.EndsAt > now)
            .Select(s => s.UserId)
            .Distinct()
            .ToListAsync(cancellationToken);

        return await SyncGoldAsync(ended.Select(s => s.UserId).Concat(currentUserIds), now, cancellationToken);
    }

    public Task SyncMembersAsync(IEnumerable<Guid> userIds) => SyncGoldAsync(userIds, DateTime.UtcNow);

    private Task<List<Subscription>> ActivePeriodsAsync(Guid userId) =>
        _dbContext.Subscriptions.Where(s => s.UserId == userId && s.Status == SubscriptionStatus.Active).ToListAsync();

    /// Sets each member's IsGold from their periods. Returns how many profiles changed.
    private async Task<int> SyncGoldAsync(IEnumerable<Guid> userIds, DateTime now, CancellationToken cancellationToken = default)
    {
        var ids = userIds.Distinct().ToList();
        if (ids.Count == 0) return 0;

        var paidIds = (await _dbContext.Subscriptions
                .Where(s => ids.Contains(s.UserId) && s.Status == SubscriptionStatus.Active && s.StartsAt <= now && s.EndsAt > now)
                .Select(s => s.UserId)
                .Distinct()
                .ToListAsync(cancellationToken))
            .ToHashSet();

        // A member without a profile yet has nothing to sync; their profile picks it up on
        // the next refresh once created.
        var profiles = await _dbContext.Profiles.Where(p => ids.Contains(p.UserId)).ToListAsync(cancellationToken);
        var changed = 0;
        foreach (var profile in profiles)
        {
            var shouldBeGold = paidIds.Contains(profile.UserId);
            if (profile.IsGold != shouldBeGold)
            {
                profile.SetGoldStatus(shouldBeGold);
                changed++;
            }
        }

        if (changed > 0)
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        return changed;
    }
}
