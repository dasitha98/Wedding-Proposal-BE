using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Wedding_Proposal_BE.Features.Auth.Application.Interfaces;
using Wedding_Proposal_BE.Features.Auth.Infrastructure.Options;
using Wedding_Proposal_BE.Features.Auth.Infrastructure.Services;

namespace Wedding_Proposal_BE.Features.Auth;

/// Registers everything the Auth feature owns: JWT bearer authentication, options binding,
/// and its scoped services. Keeps Program.cs a thin composition root.
public static class AuthServiceRegistration
{
    public static IServiceCollection AddAuthFeature(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<JwtOptions>(configuration.GetSection(JwtOptions.SectionName));
        var jwtOptions = configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>()
            ?? throw new InvalidOperationException("Jwt configuration section is missing.");

        // HS256 needs at least a 256-bit key; fail at startup with a clear message rather than
        // on the first sign-in (or, worse, run with a short, brute-forceable key).
        if (Encoding.UTF8.GetByteCount(jwtOptions.SigningKey) < 32)
        {
            throw new InvalidOperationException(
                "Jwt:SigningKey must be set to a random secret of at least 32 bytes (user-secrets locally, Jwt__SigningKey in production).");
        }

        services.Configure<GoogleAuthOptions>(configuration.GetSection(GoogleAuthOptions.SectionName));

        services
            .AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = jwtOptions.Issuer,
                    ValidateAudience = true,
                    ValidAudience = jwtOptions.Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.SigningKey)),
                    // Only the algorithm we sign with — never "none" or anything negotiable.
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    ValidateLifetime = true,
                    RequireExpirationTime = true,
                    ClockSkew = TimeSpan.Zero
                };

                // A signed JWT stays valid until it expires on its own, so without this a
                // password change, suspension, role removal or account deletion only took
                // effect up to AccessTokenMinutes later. Each token carries the user's security
                // stamp (rotated by all of those), checked here with one primary-key lookup.
                options.Events = new JwtBearerEvents { OnTokenValidated = AccessTokenRevocationCheck.ValidateAsync };
            });

        services.AddSingleton<OtpIssueLimiter>();
        services.AddScoped<TokenClaimsFactory>();
        services.AddScoped<ITokenService, TokenService>();

        // Delivery for OTP codes goes through the Notification feature's IEmailSender —
        // registered by AddNotificationFeature, which must run before AddAuthFeature.
        services.AddScoped<IOtpSender, EmailOtpSender>();

        // Shared by every use case below that issues an authenticated session.
        services.AddScoped<IAuthResponseFactory, AuthResponseFactory>();

        services.AddScoped<IRegistrationService, RegistrationService>();
        services.AddScoped<ISessionService, SessionService>();
        services.AddScoped<IPasswordService, PasswordService>();
        services.AddScoped<IAccountService, AccountService>();
        services.AddScoped<IGoogleSignInService, GoogleSignInService>();

        // Google OIDC sign-in: a memory cache for the short-lived, single-use PKCE/nonce
        // transactions (see GoogleOidcTransactionStore for why this must become a distributed
        // cache if the API ever runs as more than one instance), and a typed HttpClient for
        // the authorization-code exchange call to Google's token endpoint.
        services.AddMemoryCache();
        services.AddSingleton<IGoogleOidcTransactionStore, GoogleOidcTransactionStore>();
        services.AddHttpClient<IGoogleOidcClient, GoogleOidcClient>();

        return services;
    }
}
