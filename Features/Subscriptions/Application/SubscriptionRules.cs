using Wedding_Proposal_BE.Features.Subscriptions.Domain.Entities;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Enums;

namespace Wedding_Proposal_BE.Features.Subscriptions.Application;

/// Pure rules over a member's subscription periods, shared by every service in the feature.
public static class SubscriptionRules
{
    public const string SriLanka = "Sri Lanka";

    /// Plan code and gateway name saved on the free promotional payment and its period.
    public const string PromotionPlanCode = "gold-promo";
    public const string PromotionGateway = "promotion";

    /// Members living in Sri Lanka get local (LKR) prices; everyone else, and members without
    /// a country yet, get international prices.
    public static PricingRegion RegionFor(string? country) =>
        string.Equals(country?.Trim(), SriLanka, StringComparison.OrdinalIgnoreCase)
            ? PricingRegion.SriLanka
            : PricingRegion.International;

    /// Whole months from start to end, rounded up (at least one), for the Months column of a
    /// period whose end date is fixed rather than counted in months.
    public static int MonthsBetween(DateTime start, DateTime end)
    {
        var months = (end.Year - start.Year) * 12 + end.Month - start.Month;
        if (start.AddMonths(months) < end) months++;
        return Math.Max(1, months);
    }

    public static bool IsPaidAt(IEnumerable<Subscription> subscriptions, DateTime moment) =>
        subscriptions.Any(s => s.IsCurrentAt(moment));

    /// When a newly bought or granted period should start: straight away, or when the
    /// member's already-paid time runs out, so buying early never wastes days.
    public static DateTime NextStartAt(IEnumerable<Subscription> subscriptions, DateTime now) =>
        PaidUntil(subscriptions, now) ?? now;

    /// The end of the unbroken run of Active periods covering "now", following periods that
    /// start exactly when (or before) the previous one ends. Null when not paid right now.
    public static DateTime? PaidUntil(IEnumerable<Subscription> subscriptions, DateTime now)
    {
        var active = subscriptions
            .Where(s => s.Status == SubscriptionStatus.Active && s.EndsAt > now)
            .OrderBy(s => s.StartsAt)
            .ToList();

        DateTime? until = null;
        foreach (var period in active)
        {
            var reaches = until ?? now;
            if (period.StartsAt > reaches) break; // a gap: the run ends here
            if (period.EndsAt > reaches) until = period.EndsAt;
        }

        return until;
    }
}
