namespace Wedding_Proposal_BE.Features.Subscriptions.Domain.Enums;

public enum SubscriptionStatus
{
    /// Paid for (or granted) and not cancelled. It is current while StartsAt <= now < EndsAt;
    /// one bought while another is running starts when that one ends.
    Active,
    /// The period ran out (set by the expiry job).
    Expired,
    /// Ended early by an admin.
    Cancelled
}

/// How the member got the subscription.
public enum SubscriptionSource
{
    Payment,
    AdminGrant
}

public enum PaymentStatus
{
    /// Checkout started; waiting for the gateway (or an admin) to confirm the money arrived.
    Pending,
    Paid,
    /// The gateway reported a failure, or an admin rejected it.
    Failed,
    /// Abandoned by the member before it was paid.
    Cancelled
}

/// Plans are priced by where the member lives.
public enum PricingRegion
{
    SriLanka,
    International
}

/// How the member pays. Each method is served by one IPaymentGateway.
public enum PaymentMethod
{
    /// Online card payment through a hosted gateway.
    Card,
    /// Bank transfer or deposit: the member uploads the slip and an admin confirms it.
    BankTransfer
}
