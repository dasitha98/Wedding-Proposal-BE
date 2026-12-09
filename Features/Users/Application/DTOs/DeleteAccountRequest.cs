using System.ComponentModel.DataAnnotations;

namespace Wedding_Proposal_BE.Features.Users.Application.DTOs;

public class DeleteAccountRequest
{
    /// Required for accounts that have a password. Accounts that only ever signed in with
    /// Google have none, and are confirmed by their (already authenticated) session alone.
    [MaxLength(128)]
    public string? Password { get; set; }
}
