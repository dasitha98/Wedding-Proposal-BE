using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;
using Wedding_Proposal_BE.Shared.Infrastructure.Identity;

namespace Wedding_Proposal_BE.Features.Auth.Infrastructure.Services;

/// Runs after the JWT's signature/issuer/audience/lifetime checks pass, and rejects a token
/// whose user no longer exists, is suspended, or whose security stamp has changed since the
/// token was issued (password change/reset, email change, role change, suspension).
public static class AccessTokenRevocationCheck
{
    public const string SecurityStampClaim = "stamp";

    public static async Task ValidateAsync(TokenValidatedContext context)
    {
        var principal = context.Principal;
        var stamp = principal?.FindFirstValue(SecurityStampClaim);
        if (!Guid.TryParse(principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) || string.IsNullOrEmpty(stamp))
        {
            context.Fail("Token is missing its subject or security stamp.");
            return;
        }

        var dbContext = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
        var user = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.SecurityStamp, u.LockoutEnd })
            .FirstOrDefaultAsync(context.HttpContext.RequestAborted);

        if (user is null || user.SecurityStamp != stamp || AccountLockout.IsSuspended(user.LockoutEnd))
        {
            context.Fail("Token has been revoked.");
        }
    }
}
