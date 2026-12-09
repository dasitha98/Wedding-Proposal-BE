using Microsoft.Extensions.Options;
using Wedding_Proposal_BE.Features.Subscriptions.Application.DTOs;
using Wedding_Proposal_BE.Features.Subscriptions.Application.Interfaces;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Entities;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Enums;
using Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.Options;

namespace Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.Gateways;

/// Online card payments: the slot a provider (e.g. PayHere) plugs into. Until one is
/// connected it reports itself unavailable, so checkout refuses card and the apps show
/// "coming soon".
///
/// To connect a provider: build its hosted-checkout request in StartCheckoutAsync and return
/// the page as RedirectUrl, add an endpoint for its server notification that verifies the
/// signature and calls IMembershipService.ActivateFromPaymentAsync, then set
/// Subscriptions:Card:Enabled = true.
public class CardPaymentGateway : IPaymentGateway
{
    public const string GatewayName = "card";

    private readonly CardPaymentOptions _options;

    public CardPaymentGateway(IOptions<SubscriptionOptions> options)
    {
        _options = options.Value.Card;
    }

    public string Name => GatewayName;

    public PaymentMethod Method => PaymentMethod.Card;

    // Stays off even if enabled in config until StartCheckoutAsync is implemented.
    public bool IsAvailable => _options.Enabled && IsImplemented;

    private const bool IsImplemented = false;

    public PaymentMethodResponse Describe() => new(Method, IsAvailable, null, null, null);

    public Task<CheckoutSession> StartCheckoutAsync(Payment payment, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Card payments are not connected to a provider yet.");
}
