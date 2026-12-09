using Wedding_Proposal_BE.Features.Profiles.Application.DTOs;
using Wedding_Proposal_BE.Shared.Common;
using Profile = Wedding_Proposal_BE.Features.Profiles.Domain.Entities.Profile;

namespace Wedding_Proposal_BE.Features.Profiles.Application;

/// The one place a ProfileSummaryResponse is built, so every list (requests, favourites,
/// conversations, blocked) reports presence the same way. Photos must be loaded.
public static class ProfileSummaryMapper
{
    public static ProfileSummaryResponse ToSummary(Profile profile, DateTime? ownerLastActiveAt) => new(
        profile.Id,
        profile.FirstName,
        profile.LastName,
        // Lists are seen by anyone, so only a public (non-private) photo may be the thumbnail.
        profile.Photos.Where(p => !p.IsBlurred).OrderBy(p => p.Order).Select(p => p.Uri).FirstOrDefault(),
        profile.CalculateAge(),
        profile.Residency.City,
        Presence.Label(ownerLastActiveAt),
        profile.IsGold,
        Presence.IsOnline(ownerLastActiveAt));
}
