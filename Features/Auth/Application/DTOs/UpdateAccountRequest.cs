using System.ComponentModel.DataAnnotations;

namespace Wedding_Proposal_BE.Features.Auth.Application.DTOs;

public class UpdateAccountRequest
{
    [Required, MaxLength(50)]
    public string FirstName { get; set; } = string.Empty;

    [Required, MaxLength(50)]
    public string LastName { get; set; } = string.Empty;

    [Required, EmailAddress]
    public string Email { get; set; } = string.Empty;

    /// Required when Email changes (for accounts that have a password): a stolen access token
    /// alone must not be enough to move the account to an attacker-controlled address.
    [MaxLength(PasswordLimits.MaxLength)]
    public string? CurrentPassword { get; set; }
}
