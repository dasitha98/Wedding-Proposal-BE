using System.Security.Cryptography;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Enums;

namespace Wedding_Proposal_BE.Features.Subscriptions.Domain.Entities;

/// One attempt to pay for a plan. The amount, currency and plan are copied in at checkout,
/// so later price changes never alter what a member was charged. Payments are financial
/// records: they are never deleted, only moved between statuses.
public class Payment
{
    public const int MaxReferenceLength = 100;
    public const int MaxNoteLength = 500;
    public const int MaxSlipFileNameLength = 200;

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }

    /// Our order number, shown to the member and sent to the gateway (e.g. as its order id).
    public string OrderReference { get; private set; } = string.Empty;

    public string PlanCode { get; private set; } = string.Empty;
    public int Months { get; private set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = string.Empty;
    public PaymentStatus Status { get; private set; }

    /// How the member chose to pay; decides which gateway handles it.
    public PaymentMethod Method { get; private set; }

    /// Which IPaymentGateway handles it, e.g. "bank-transfer" or "card".
    public string Gateway { get; private set; } = string.Empty;

    /// The gateway's own transaction id, or the bank/receipt reference an admin entered.
    public string? GatewayReference { get; private set; }

    public string? Note { get; private set; }

    /// Bank-transfer slip, stored privately: this is the storage key (never a public URL),
    /// so only short-lived signed links to it are ever handed out.
    public string? SlipKey { get; private set; }
    public string? SlipContentType { get; private set; }
    public string? SlipFileName { get; private set; }
    public DateTime? SlipUploadedAt { get; private set; }

    /// Why an admin rejected it, shown to the member so they can fix it and pay again.
    public string? RejectionReason { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public DateTime? PaidAt { get; private set; }

    /// The admin who confirmed a manual payment. Null when a gateway confirmed it.
    public Guid? ConfirmedByUserId { get; private set; }

    /// The subscription this payment bought, once paid.
    public Guid? SubscriptionId { get; private set; }

    /// Optimistic-concurrency token, so a payment can't be confirmed twice at once (which
    /// would create two subscriptions for one payment).
    public Guid Version { get; private set; }

    public bool IsPending => Status == PaymentStatus.Pending;

    public bool HasSlip => SlipKey is not null;

    /// Waiting on our team: the slip is in and the payment hasn't been decided yet.
    public bool IsAwaitingReview => IsPending && HasSlip;

    private Payment()
    {
    }

    public static Payment Create(Guid userId, string planCode, int months, decimal amount, string currency, PaymentMethod method, string gateway)
    {
        var now = DateTime.UtcNow;
        return new Payment
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            OrderReference = NewOrderReference(),
            PlanCode = planCode,
            Months = months,
            Amount = amount,
            Currency = currency,
            Status = PaymentStatus.Pending,
            Method = method,
            Gateway = gateway,
            CreatedAt = now,
            UpdatedAt = now,
            Version = Guid.NewGuid()
        };
    }

    /// Records the gateway's reference when checkout starts (e.g. a hosted-session id).
    public void AttachGatewayReference(string? reference)
    {
        GatewayReference = Trim(reference, MaxReferenceLength);
        Touch(DateTime.UtcNow);
    }

    /// Records (or replaces) the bank slip. Callers check it is a pending bank transfer.
    public void AttachSlip(string key, string contentType, string? fileName)
    {
        var now = DateTime.UtcNow;
        SlipKey = key;
        SlipContentType = contentType;
        SlipFileName = Trim(fileName, MaxSlipFileNameLength);
        SlipUploadedAt = now;
        Touch(now);
    }

    public void MarkPaid(Guid subscriptionId, string? reference, Guid? confirmedByUserId, string? note)
    {
        var now = DateTime.UtcNow;
        Status = PaymentStatus.Paid;
        PaidAt = now;
        SubscriptionId = subscriptionId;
        ConfirmedByUserId = confirmedByUserId;
        GatewayReference = Trim(reference, MaxReferenceLength) ?? GatewayReference;
        Note = Trim(note, MaxNoteLength) ?? Note;
        Touch(now);
    }

    public void MarkFailed(string? note)
    {
        Status = PaymentStatus.Failed;
        Note = Trim(note, MaxNoteLength) ?? Note;
        RejectionReason = Trim(note, MaxNoteLength);
        Touch(DateTime.UtcNow);
    }

    public void Cancel()
    {
        Status = PaymentStatus.Cancelled;
        Touch(DateTime.UtcNow);
    }

    private void Touch(DateTime now)
    {
        UpdatedAt = now;
        Version = Guid.NewGuid();
    }

    /// e.g. "WP-7K2Q9XAD": short enough to read out or type into a bank-transfer reference.
    /// No 0/O/1/I, so it can't be misread.
    private static string NewOrderReference()
    {
        const string alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
        Span<char> code = stackalloc char[8];
        for (var i = 0; i < code.Length; i++)
        {
            code[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        }

        return $"WP-{new string(code)}";
    }

    private static string? Trim(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
}
