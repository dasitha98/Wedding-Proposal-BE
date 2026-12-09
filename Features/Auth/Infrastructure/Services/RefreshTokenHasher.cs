using System.Security.Cryptography;
using System.Text;

namespace Wedding_Proposal_BE.Features.Auth.Infrastructure.Services;

/// Refresh tokens are bearer credentials valid for days, so only their SHA-256 is stored: a
/// leaked database dump or backup then can't be replayed as live sessions. A plain fast hash
/// is enough here (unlike passwords) because the token is 64 random bytes, not guessable.
public static class RefreshTokenHasher
{
    public static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
