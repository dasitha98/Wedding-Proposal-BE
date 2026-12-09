namespace Wedding_Proposal_BE.Features.Auth.Infrastructure.Options;

public class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public string SigningKey { get; set; } = string.Empty;
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 7;
    /// Hard cap on one sign-in, however often it is refreshed. After this the user must sign in again.
    public int MaxSessionDays { get; set; } = 30;
}
