namespace Wedding_Proposal_BE.Features.Users.Application.DTOs;

/// HasPassword tells the client whether deleting the account needs a password (false for
/// accounts that only sign in with Google).
public record UserResponse(Guid Id, string FirstName, string LastName, string Email, DateTime CreatedAt, bool HasPassword);
