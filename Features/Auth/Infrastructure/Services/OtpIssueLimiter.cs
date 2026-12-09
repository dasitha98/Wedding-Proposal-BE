using Microsoft.Extensions.Caching.Memory;

namespace Wedding_Proposal_BE.Features.Auth.Infrastructure.Services;

/// Caps how many OTP codes one email address can be sent per day, per purpose. The 60s resend
/// cooldown and 5 attempts per code alone still allow ~7,200 guesses a day against a 6-digit
/// code (≈0.7% daily success for a patient attacker) and unlimited email spam to a victim;
/// with this cap it is at most MaxPerDay × 5 guesses.
///
/// In-memory, like GoogleOidcTransactionStore: fine for a single API instance, and a restart
/// only resets the counters. Move to a distributed cache if the API is ever scaled out.
public class OtpIssueLimiter
{
    public const int MaxPerDay = 10;
    private static readonly TimeSpan Window = TimeSpan.FromDays(1);

    private readonly IMemoryCache _cache;
    private readonly object _gate = new();

    public OtpIssueLimiter(IMemoryCache cache)
    {
        _cache = cache;
    }

    /// Records one issuance and returns false once the daily cap for this email is reached.
    public bool TryAcquire(string purpose, string normalizedEmail)
    {
        var key = $"otp-issue:{purpose}:{normalizedEmail}";
        lock (_gate)
        {
            var counter = _cache.GetOrCreate(key, entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = Window;
                return new Counter();
            })!;

            if (counter.Count >= MaxPerDay) return false;
            counter.Count++;
            return true;
        }
    }

    private sealed class Counter
    {
        public int Count;
    }
}
