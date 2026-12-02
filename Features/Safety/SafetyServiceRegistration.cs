using Wedding_Proposal_BE.Features.Safety.Application.Interfaces;
using Wedding_Proposal_BE.Features.Safety.Infrastructure.Services;

namespace Wedding_Proposal_BE.Features.Safety;

public static class SafetyServiceRegistration
{
    public static IServiceCollection AddSafetyFeature(this IServiceCollection services)
    {
        services.AddScoped<IBlockService, BlockService>();
        services.AddScoped<IReportService, ReportService>();
        return services;
    }
}
