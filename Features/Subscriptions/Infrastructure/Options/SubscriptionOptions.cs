namespace Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.Options;

/// "Subscriptions" configuration section. Everything is optional: without it the built-in
/// plans (the prices the mobile app shows) and a 15-minute expiry check are used.
///
/// Example (appsettings.json):
/// "Subscriptions": {
///   "ExpiryCheckMinutes": 15,
///   "SriLanka":      { "Currency": "LKR", "Plans": [ { "Months": 1, "Price": 2500 }, ... ] },
///   "International": { "Currency": "USD", "Plans": [ { "Months": 1, "Price": 35.00 }, ... ] }
/// }
public class SubscriptionOptions
{
    public const string SectionName = "Subscriptions";

    /// How often expired periods are closed and Gold is re-synced. 0 or less turns the
    /// background check off.
    public int ExpiryCheckMinutes { get; set; } = 15;

    // Null (rather than pre-filled) on purpose: the configuration binder appends to an
    // existing list, so defaults live in ConfiguredPlanCatalog and apply only when unset.
    public RegionPricingOptions? SriLanka { get; set; }
    public RegionPricingOptions? International { get; set; }

    /// The account members transfer to, shown on the bank-slip payment screen.
    /// "BankTransfer": { "BankName": "...", "AccountName": "...", "AccountNumber": "...", "Branch": "...", "SwiftCode": "..." }
    public BankTransferOptions BankTransfer { get; set; } = new();

    /// Online card payments. Off until a provider (e.g. PayHere) is connected; while off,
    /// the app shows card as "coming soon".
    public CardPaymentOptions Card { get; set; } = new();

    /// Free Gold for every member until a fixed date, claimed with one tap in the app.
    /// "Promotion": { "Enabled": true, "EndsAt": "2027-04-01T00:00:00Z" }
    public PromotionOptions Promotion { get; set; } = new();
}

public class PromotionOptions
{
    public bool Enabled { get; set; }

    /// When every promotional Gold period ends (UTC). The offer can be claimed until then.
    public DateTimeOffset? EndsAt { get; set; }

    /// The end date while the offer is open at the given moment, otherwise null.
    public DateTime? OpenUntil(DateTime now) =>
        Enabled && EndsAt is { } endsAt && endsAt.UtcDateTime > now ? endsAt.UtcDateTime : null;
}

public class BankTransferOptions
{
    public bool Enabled { get; set; } = true;
    public string? BankName { get; set; }
    public string? AccountName { get; set; }
    public string? AccountNumber { get; set; }
    public string? Branch { get; set; }
    public string? SwiftCode { get; set; }

    /// Largest slip accepted, in megabytes.
    public int MaxSlipMegabytes { get; set; } = 5;
}

public class CardPaymentOptions
{
    public bool Enabled { get; set; }
}

public class RegionPricingOptions
{
    /// ISO 4217 code, e.g. "LKR" or "USD".
    public string? Currency { get; set; }
    public List<PlanOptions>? Plans { get; set; }
}

public class PlanOptions
{
    public int Months { get; set; }
    public decimal Price { get; set; }
    public bool IsMostPopular { get; set; }
}
