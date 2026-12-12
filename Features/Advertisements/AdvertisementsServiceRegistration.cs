using Wedding_Proposal_BE.Features.Advertisements.Application.Interfaces;
using Wedding_Proposal_BE.Features.Advertisements.Infrastructure.Services;

namespace Wedding_Proposal_BE.Features.Advertisements;

public static class AdvertisementsServiceRegistration
{
    public static IServiceCollection AddAdvertisementsFeature(this IServiceCollection services)
    {
        services.AddScoped<IAdvertisementService, AdvertisementService>();
        return services;
    }
}
