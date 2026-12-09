using Wedding_Proposal_BE.Features.Subscriptions.Domain.Enums;

namespace Wedding_Proposal_BE.Features.Subscriptions.Domain.Entities;

/// One paid (or granted) period of Gold membership. Buying again while a period is running
/// adds a new period that starts when the running one ends, so members never lose days.
/// A member is paid while any Active period covers "now" (see IsCurrentAt).
public class Subscription
{
    public const int MaxNoteLength = 500;

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }

    /// The plan bought, or "admin-grant" for a granted period.
    public string PlanCode { get; private set; } = string.Empty;
    public int Months { get; private set; }
    public DateTime StartsAt { get; private set; }
    public DateTime EndsAt { get; private set; }
    public SubscriptionStatus Status { get; private set; }
    public SubscriptionSource Source { get; private set; }

    /// The payment that bought it (Source = Payment).
    public Guid? PaymentId { get; private set; }

    /// The admin who granted or cancelled it.
    public Guid? ChangedByUserId { get; private set; }

    public string? Note { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public DateTime? CancelledAt { get; private set; }

    private Subscription()
    {
    }

    public static Subscription FromPayment(Guid userId, string planCode, int months, DateTime startsAt, Guid paymentId) =>
        Create(userId, planCode, months, startsAt, SubscriptionSource.Payment, paymentId, changedByUserId: null, note: null);

    public static Subscription Grant(Guid userId, int months, DateTime startsAt, Guid adminUserId, string? note) =>
        Create(userId, "admin-grant", months, startsAt, SubscriptionSource.AdminGrant, paymentId: null, adminUserId, note);

    /// A period bought by a payment that ends on a fixed date (the free promotion) instead of
    /// after a number of months. Months records the length rounded up, for display.
    public static Subscription FromPaymentUntil(Guid userId, string planCode, int months, DateTime startsAt, DateTime endsAt, Guid paymentId, string? note)
    {
        if (endsAt <= startsAt)
        {
            throw new ArgumentOutOfRangeException(nameof(endsAt), "A subscription must end after it starts.");
        }

        var subscription = Create(userId, planCode, months, startsAt, SubscriptionSource.Payment, paymentId, changedByUserId: null, note);
        subscription.EndsAt = endsAt;
        return subscription;
    }

    private static Subscription Create(
        Guid userId, string planCode, int months, DateTime startsAt, SubscriptionSource source,
        Guid? paymentId, Guid? changedByUserId, string? note)
    {
        if (months <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(months), "A subscription lasts at least one month.");
        }

        var now = DateTime.UtcNow;
        return new Subscription
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            PlanCode = planCode,
            Months = months,
            StartsAt = startsAt,
            EndsAt = startsAt.AddMonths(months),
            Status = SubscriptionStatus.Active,
            Source = source,
            PaymentId = paymentId,
            ChangedByUserId = changedByUserId,
            Note = TrimNote(note),
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    /// Whether this period makes the member paid at the given moment.
    public bool IsCurrentAt(DateTime moment) =>
        Status == SubscriptionStatus.Active && StartsAt <= moment && moment < EndsAt;

    public void MarkExpired()
    {
        Status = SubscriptionStatus.Expired;
        UpdatedAt = DateTime.UtcNow;
    }

    public void Cancel(Guid adminUserId, string? note)
    {
        var now = DateTime.UtcNow;
        Status = SubscriptionStatus.Cancelled;
        CancelledAt = now;
        ChangedByUserId = adminUserId;
        Note = TrimNote(note) ?? Note;
        UpdatedAt = now;
    }

    private static string? TrimNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return null;
        var trimmed = note.Trim();
        return trimmed.Length <= MaxNoteLength ? trimmed : trimmed[..MaxNoteLength];
    }
}
