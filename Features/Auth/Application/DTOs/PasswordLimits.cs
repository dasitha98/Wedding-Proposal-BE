namespace Wedding_Proposal_BE.Features.Auth.Application.DTOs;

/// Server-side password rules. MinLength is enforced by Identity (Program.cs); MaxLength by
/// the request DTOs, so nobody can make the server hash megabyte-sized "passwords".
public static class PasswordLimits
{
    public const int MinLength = 8;
    public const int MaxLength = 128;
}
