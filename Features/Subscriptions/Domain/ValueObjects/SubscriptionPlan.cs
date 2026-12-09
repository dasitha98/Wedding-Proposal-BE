using Wedding_Proposal_BE.Features.Subscriptions.Domain.Enums;

namespace Wedding_Proposal_BE.Features.Subscriptions.Domain.ValueObjects;

/// A Gold plan as offered in one pricing region. Plans are configuration, not stored rows:
/// a Payment copies the plan's code, length, price and currency at checkout.
public sealed record SubscriptionPlan(
    string Code,
    string Name,
    int Months,
    decimal Price,
    string Currency,
    PricingRegion Region,
    bool IsMostPopular);
