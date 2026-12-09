using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Features.Admin.Application.DTOs;
using Wedding_Proposal_BE.Features.Admin.Infrastructure.Services;
using Wedding_Proposal_BE.Features.Subscriptions.Application.DTOs;
using Wedding_Proposal_BE.Features.Subscriptions.Application.Interfaces;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Entities;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Enums;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;

namespace Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.Services;

public class AdminSubscriptionService : IAdminSubscriptionService
{
    private readonly AppDbContext _dbContext;
    private readonly IMembershipService _membership;
    private readonly PaymentSlipLinks _slipLinks;
    private readonly PaymentNotifier _notifier;

    public AdminSubscriptionService(
        AppDbContext dbContext, IMembershipService membership, PaymentSlipLinks slipLinks, PaymentNotifier notifier)
    {
        _dbContext = dbContext;
        _membership = membership;
        _slipLinks = slipLinks;
        _notifier = notifier;
    }

    public async Task<AdminPagedResponse<AdminSubscriptionDto>> ListSubscriptionsAsync(AdminSubscriptionListRequest request)
    {
        var query = _dbContext.Subscriptions.AsQueryable();
        if (request.Status is { } status) query = query.Where(s => s.Status == status);
        if (request.UserId is { } userId) query = query.Where(s => s.UserId == userId);
        if (MatchingUserIds(request.Search) is { } matches) query = query.Where(s => matches.Contains(s.UserId));

        var paged = await AdminPaging.ToPagedAsync(query.OrderByDescending(s => s.CreatedAt), request.Page, request.PageSize, s => s);
        var users = await UsersAsync(paged.Items.Select(s => s.UserId));
        return new AdminPagedResponse<AdminSubscriptionDto>(
            paged.Items.Select(s => ToDto(s, users)).ToList(), paged.TotalCount, paged.TotalPages, paged.Page, paged.PageSize);
    }

    public async Task<AdminPagedResponse<AdminPaymentDto>> ListPaymentsAsync(AdminPaymentListRequest request)
    {
        var query = _dbContext.Payments.AsQueryable();
        if (request.Status is { } status) query = query.Where(p => p.Status == status);
        if (request.Method is { } method) query = query.Where(p => p.Method == method);
        if (request.UserId is { } userId) query = query.Where(p => p.UserId == userId);
        if (request.AwaitingReview is { } awaiting)
        {
            query = awaiting
                ? query.Where(p => p.Status == PaymentStatus.Pending && p.SlipKey != null)
                : query.Where(p => !(p.Status == PaymentStatus.Pending && p.SlipKey != null));
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var reference = request.Search.Trim().ToUpperInvariant();
            var matches = MatchingUserIds(request.Search)!;
            query = query.Where(p => p.OrderReference == reference || matches.Contains(p.UserId));
        }

        // The review queue is worked oldest slip first; everything else newest first.
        var ordered = request.AwaitingReview == true
            ? query.OrderBy(p => p.SlipUploadedAt)
            : query.OrderByDescending(p => p.CreatedAt);
        var paged = await AdminPaging.ToPagedAsync(ordered, request.Page, request.PageSize, p => p);
        var users = await UsersAsync(paged.Items.Select(p => p.UserId));
        return new AdminPagedResponse<AdminPaymentDto>(
            paged.Items.Select(p => ToDto(p, users)).ToList(), paged.TotalCount, paged.TotalPages, paged.Page, paged.PageSize);
    }

    public async Task<Result<AdminPaymentDto>> ConfirmPaymentAsync(Guid adminUserId, Guid paymentId, AdminConfirmPaymentRequest request)
    {
        var activated = await _membership.ActivateFromPaymentAsync(paymentId, request.Reference, adminUserId, request.Note);
        if (activated.IsFailure)
        {
            return Result.Failure<AdminPaymentDto>(activated.Error!, activated.ErrorCode);
        }

        return Result.Success(await PaymentDtoAsync(paymentId));
    }

    public async Task<Result<AdminPaymentDto>> RejectPaymentAsync(Guid paymentId, AdminRejectPaymentRequest request)
    {
        var payment = await _dbContext.Payments.FirstOrDefaultAsync(p => p.Id == paymentId);
        if (payment is null)
        {
            return Result.Failure<AdminPaymentDto>("This payment could not be found.", "PAYMENT_NOT_FOUND");
        }

        if (!payment.IsPending)
        {
            return Result.Failure<AdminPaymentDto>("This payment is no longer waiting to be confirmed.", "PAYMENT_NOT_PENDING");
        }

        payment.MarkFailed(request.Note);
        try
        {
            await _dbContext.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure<AdminPaymentDto>("This payment is no longer waiting to be confirmed.", "PAYMENT_NOT_PENDING");
        }

        await _notifier.RejectedAsync(payment);

        return Result.Success(await PaymentDtoAsync(paymentId));
    }

    public async Task<Result<AdminSubscriptionDto>> GrantAsync(Guid adminUserId, AdminGrantSubscriptionRequest request)
    {
        var granted = await _membership.GrantAsync(request.UserId, request.Months, adminUserId, request.Note);
        return granted.IsSuccess
            ? Result.Success(ToDto(granted.Value, await UsersAsync([granted.Value.UserId])))
            : Result.Failure<AdminSubscriptionDto>(granted.Error!, granted.ErrorCode);
    }

    public async Task<Result<AdminSubscriptionDto>> CancelSubscriptionAsync(Guid adminUserId, Guid subscriptionId, AdminCancelSubscriptionRequest request)
    {
        var cancelled = await _membership.CancelAsync(subscriptionId, adminUserId, request.Note);
        return cancelled.IsSuccess
            ? Result.Success(ToDto(cancelled.Value, await UsersAsync([cancelled.Value.UserId])))
            : Result.Failure<AdminSubscriptionDto>(cancelled.Error!, cancelled.ErrorCode);
    }

    private async Task<AdminPaymentDto> PaymentDtoAsync(Guid paymentId)
    {
        var payment = await _dbContext.Payments.AsNoTracking().FirstAsync(p => p.Id == paymentId);
        return ToDto(payment, await UsersAsync([payment.UserId]));
    }

    /// Members whose email or name contains the search text; null when there is no search.
    private IQueryable<Guid>? MatchingUserIds(string? search)
    {
        if (string.IsNullOrWhiteSpace(search)) return null;
        var term = search.Trim().ToLower();
        return _dbContext.Users
            .Where(u => (u.Email ?? "").ToLower().Contains(term) ||
                        (u.FirstName + " " + u.LastName).ToLower().Contains(term))
            .Select(u => u.Id);
    }

    private async Task<Dictionary<Guid, (string? Email, string Name)>> UsersAsync(IEnumerable<Guid> userIds)
    {
        var ids = userIds.Distinct().ToList();
        return await _dbContext.Users
            .Where(u => ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => (u.Email, $"{u.FirstName} {u.LastName}".Trim()));
    }

    private static AdminSubscriptionDto ToDto(Subscription s, Dictionary<Guid, (string? Email, string Name)> users)
    {
        var user = users.GetValueOrDefault(s.UserId);
        return new AdminSubscriptionDto(
            s.Id, s.UserId, user.Email, user.Name, s.PlanCode, s.Months, s.StartsAt, s.EndsAt, s.Status, s.Source,
            s.PaymentId, s.ChangedByUserId, s.Note, s.CreatedAt, s.CancelledAt);
    }

    private AdminPaymentDto ToDto(Payment p, Dictionary<Guid, (string? Email, string Name)> users)
    {
        var user = users.GetValueOrDefault(p.UserId);
        return new AdminPaymentDto(
            p.Id, p.UserId, user.Email, user.Name, p.OrderReference, p.PlanCode, p.Months, p.Amount, p.Currency, p.Status,
            p.Method, p.Gateway, p.GatewayReference, p.Note, p.SubscriptionId, p.ConfirmedByUserId, p.CreatedAt, p.PaidAt,
            _slipLinks.UrlFor(p), p.SlipFileName, p.SlipContentType, p.SlipUploadedAt, p.IsAwaitingReview, p.RejectionReason);
    }
}
