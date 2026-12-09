using Microsoft.Extensions.Options;
using Wedding_Proposal_BE.Features.Subscriptions.Application.Interfaces;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Enums;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.ValueObjects;
using Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.Options;

namespace Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.Services;

/// Plans from the "Subscriptions" configuration section, falling back to the built-in prices.
/// Validated once at startup, so a bad price or duplicate plan fails fast instead of at checkout.
public class ConfiguredPlanCatalog : ISubscriptionPlanCatalog
{
    // The prices the mobile app's plan picker shows.
    private static readonly RegionPricingOptions DefaultSriLanka = new()
    {
        Currency = "LKR",
        Plans =
        [
            new PlanOptions { Months = 1, Price = 2500m },
            new PlanOptions { Months = 2, Price = 4000m, IsMostPopular = true },
            new PlanOptions { Months = 3, Price = 6500m }
        ]
    };

    // The app shows "$3,500 / $5,999 / $7,999"; read as US cents. Confirm before charging.
    private static readonly RegionPricingOptions DefaultInternational = new()
    {
        Currency = "USD",
        Plans =
        [
            new PlanOptions { Months = 1, Price = 35.00m },
            new PlanOptions { Months = 2, Price = 59.99m, IsMostPopular = true },
            new PlanOptions { Months = 3, Price = 79.99m }
        ]
    };

    private readonly IReadOnlyDictionary<PricingRegion, IReadOnlyList<SubscriptionPlan>> _plans;

    public ConfiguredPlanCatalog(IOptions<SubscriptionOptions> options)
    {
        _plans = new Dictionary<PricingRegion, IReadOnlyList<SubscriptionPlan>>
        {
            [PricingRegion.SriLanka] = Build(PricingRegion.SriLanka, options.Value.SriLanka, DefaultSriLanka),
            [PricingRegion.International] = Build(PricingRegion.International, options.Value.International, DefaultInternational)
        };
    }

    public IReadOnlyList<SubscriptionPlan> GetPlans(PricingRegion region) => _plans[region];

    public SubscriptionPlan? Find(string planCode, PricingRegion region) =>
        _plans[region].FirstOrDefault(p => string.Equals(p.Code, planCode?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// "gold-1m", "gold-2m"... The code is the same in every region; the price isn't.
    public static string CodeFor(int months) => $"gold-{months}m";

    private static IReadOnlyList<SubscriptionPlan> Build(PricingRegion region, RegionPricingOptions? configured, RegionPricingOptions fallback)
    {
        var currency = string.IsNullOrWhiteSpace(configured?.Currency) ? fallback.Currency! : configured.Currency.Trim().ToUpperInvariant();
        var plans = configured?.Plans is { Count: > 0 } list ? list : fallback.Plans!;

        if (currency.Length != 3)
        {
            throw new InvalidOperationException($"Subscriptions:{region}:Currency must be a 3-letter ISO code.");
        }

        if (plans.Any(p => p.Months is < 1 or > 36 || p.Price <= 0))
        {
            throw new InvalidOperationException($"Subscriptions:{region}:Plans need 1-36 months and a price above 0.");
        }

        if (plans.Select(p => p.Months).Distinct().Count() != plans.Count)
        {
            throw new InvalidOperationException($"Subscriptions:{region}:Plans has two plans with the same number of months.");
        }

        return plans
            .OrderBy(p => p.Months)
            .Select(p => new SubscriptionPlan(
                CodeFor(p.Months),
                p.Months == 1 ? "Gold · 1 Month" : $"Gold · {p.Months} Months",
                p.Months,
                decimal.Round(p.Price, 2),
                currency,
                region,
                p.IsMostPopular))
            .ToList();
    }
}
