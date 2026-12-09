using Wedding_Proposal_BE.Features.Subscriptions.Application.Interfaces;
using Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.BackgroundJobs;
using Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.Gateways;
using Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.Options;
using Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.Services;

namespace Wedding_Proposal_BE.Features.Subscriptions;

public static class SubscriptionsServiceRegistration
{
    public static IServiceCollection AddSubscriptionsFeature(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<SubscriptionOptions>(configuration.GetSection(SubscriptionOptions.SectionName));

        services.AddSingleton<ISubscriptionPlanCatalog, ConfiguredPlanCatalog>();

        // One gateway per payment method; checkout picks by the method the member chose.
        // A card provider (e.g. PayHere) is connected inside CardPaymentGateway; its payment
        // notification endpoint then calls IMembershipService.ActivateFromPaymentAsync.
        services.AddScoped<IPaymentGateway, CardPaymentGateway>();
        services.AddScoped<IPaymentGateway, BankTransferGateway>();

        services.AddSingleton<PaymentSlipLinks>();
        services.AddScoped<PaymentNotifier>();
        services.AddScoped<IMembershipService, MembershipService>();
        services.AddScoped<ISubscriptionService, SubscriptionService>();
        services.AddScoped<IAdminSubscriptionService, AdminSubscriptionService>();
        services.AddHostedService<SubscriptionExpiryJob>();

        return services;
    }
}
