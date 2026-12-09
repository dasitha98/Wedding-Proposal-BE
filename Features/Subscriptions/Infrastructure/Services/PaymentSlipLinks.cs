using Wedding_Proposal_BE.Features.Subscriptions.Domain.Entities;
using Wedding_Proposal_BE.Shared.Infrastructure.Storage;

namespace Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.Services;

/// Hands out short-lived signed links to private bank slips. Links are made fresh on every
/// read, so one copied out of the app or a log stops working within minutes.
public class PaymentSlipLinks
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private readonly IObjectStorageService _storage;

    public PaymentSlipLinks(IObjectStorageService storage)
    {
        _storage = storage;
    }

    public string? UrlFor(Payment payment) =>
        payment.SlipKey is { } key ? _storage.GetTemporaryUrl(key, Lifetime) : null;
}
