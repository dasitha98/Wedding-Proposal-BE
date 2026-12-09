using Microsoft.Extensions.Options;
using Wedding_Proposal_BE.Features.Subscriptions.Application.Interfaces;
using Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.Options;

namespace Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.BackgroundJobs;

/// Every few minutes (Subscriptions:ExpiryCheckMinutes), ends periods that have run out and
/// re-syncs Gold, so a member stops being paid shortly after their time ends, and a queued
/// period takes over when it starts. Runs once at startup too, catching up after downtime.
public class SubscriptionExpiryJob : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SubscriptionExpiryJob> _logger;
    private readonly TimeSpan _interval;

    public SubscriptionExpiryJob(IServiceScopeFactory scopeFactory, IOptions<SubscriptionOptions> options, ILogger<SubscriptionExpiryJob> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _interval = TimeSpan.FromMinutes(options.Value.ExpiryCheckMinutes);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_interval <= TimeSpan.Zero)
        {
            _logger.LogWarning("Subscription expiry check is turned off (Subscriptions:ExpiryCheckMinutes <= 0).");
            return;
        }

        using var timer = new PeriodicTimer(_interval);
        do
        {
            await RunOnceAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var membership = scope.ServiceProvider.GetRequiredService<IMembershipService>();
            var changed = await membership.RefreshAsync(DateTime.UtcNow, stoppingToken);
            if (changed > 0)
            {
                _logger.LogInformation("Subscription check updated Gold status for {Count} member(s).", changed);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            // Never let one failed run stop the job; the next tick tries again.
            _logger.LogError(ex, "Subscription expiry check failed.");
        }
    }
}
