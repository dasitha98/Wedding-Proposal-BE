using System.Globalization;
using Microsoft.Extensions.Options;
using Wedding_Proposal_BE.Features.Subscriptions.Application;
using Wedding_Proposal_BE.Features.Subscriptions.Application.DTOs;
using Wedding_Proposal_BE.Features.Subscriptions.Application.Interfaces;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Entities;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Enums;
using Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.Options;

namespace Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.Gateways;

/// Bank transfer / deposit. Checkout records a pending payment and shows the account to pay
/// into; the member uploads the slip (POST api/subscriptions/me/payments/{id}/slip) and an
/// admin checks it and confirms (POST api/admin/subscriptions/payments/{id}/confirm).
public class BankTransferGateway : IPaymentGateway
{
    public const string GatewayName = "bank-transfer";

    private readonly BankTransferOptions _options;

    public BankTransferGateway(IOptions<SubscriptionOptions> options)
    {
        _options = options.Value.BankTransfer;
    }

    public string Name => GatewayName;

    public PaymentMethod Method => PaymentMethod.BankTransfer;

    public bool IsAvailable => _options.Enabled;

    public long MaxSlipBytes => Math.Max(1, _options.MaxSlipMegabytes) * 1024L * 1024L;

    public PaymentMethodResponse Describe() =>
        new(Method, IsAvailable, Account(), MaxSlipBytes, SlipRules.AcceptedContentTypes);

    public Task<CheckoutSession> StartCheckoutAsync(Payment payment, CancellationToken cancellationToken = default)
    {
        var amount = payment.Amount.ToString("#,0.##", CultureInfo.InvariantCulture);
        var instructions =
            $"Transfer {payment.Currency} {amount} to the account below and write {payment.OrderReference} " +
            "as the reference. Then upload a photo or PDF of your bank slip. Gold is activated as soon as " +
            "our team has checked it.";

        return Task.FromResult(new CheckoutSession(RedirectUrl: null, instructions, GatewayReference: null, Account()));
    }

    private BankAccountResponse Account() =>
        new(_options.BankName, _options.AccountName, _options.AccountNumber, _options.Branch, _options.SwiftCode);
}
