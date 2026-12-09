using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wedding_Proposal_BE.Features.Profiles.Application;
using Wedding_Proposal_BE.Features.Profiles.Application.DTOs;
using Wedding_Proposal_BE.Features.Profiles.Application.Interfaces;
using Wedding_Proposal_BE.Features.Profiles.Domain.Entities;
using Wedding_Proposal_BE.Features.Profiles.Domain.Enums;
using Wedding_Proposal_BE.Features.Profiles.Domain.ValueObjects;
using Wedding_Proposal_BE.Features.Safety.Application;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;
using Wedding_Proposal_BE.Shared.Infrastructure.Identity;
using Wedding_Proposal_BE.Shared.Infrastructure.Storage;
using Profile = Wedding_Proposal_BE.Features.Profiles.Domain.Entities.Profile;

namespace Wedding_Proposal_BE.Features.Profiles.Infrastructure.Services;

public class ProfileService : IProfileService
{
    private static readonly string[] AllowedPhotoContentTypes = ["image/jpeg", "image/png", "image/webp"];
    private const long MaxPhotoBytes = 5 * 1024 * 1024;

    private readonly AppDbContext _dbContext;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IObjectStorageService _objectStorage;
    private readonly IConnectionNotifier _notifier;

    public ProfileService(
        AppDbContext dbContext,
        UserManager<ApplicationUser> userManager,
        IObjectStorageService objectStorage,
        IConnectionNotifier notifier)
    {
        _dbContext = dbContext;
        _userManager = userManager;
        _objectStorage = objectStorage;
        _notifier = notifier;
    }

    public async Task<Result<ProfileResponse>> GetByUserIdAsync(Guid userId)
    {
        var profile = await LoadProfileAsync(p => p.UserId == userId);
        if (profile is null)
        {
            // Mirrors the old FE mock's "creates a blank one on first access" behavior — the
            // account's own FirstName/LastName seed the blank profile's display name, and a
            // placeholder DateOfBirth (corrected later via UpdateAsync) unblocks profile
            // creation without a separate onboarding round trip.
            var owner = await _userManager.FindByIdAsync(userId.ToString());
            if (owner is null)
            {
                return Result.Failure<ProfileResponse>("Account not found.", "USER_NOT_FOUND");
            }

            var placeholderDateOfBirth = DateOnly.FromDateTime(DateTime.UtcNow.AddYears(-18));
            profile = Profile.CreateBlank(userId, owner.FirstName, owner.LastName, placeholderDateOfBirth);
            _dbContext.Profiles.Add(profile);
            await _dbContext.SaveChangesAsync();
        }

        return Result.Success(await ToResponseAsync(profile, userId));
    }

    public async Task<Result<ProfileResponse>> GetByIdAsync(Guid profileId, Guid? viewerUserId)
    {
        var profile = await LoadProfileAsync(p => p.Id == profileId);
        // Someone who blocked the viewer simply disappears for them (same answer as a missing
        // profile, so the block itself isn't revealed). The blocker still sees the profile.
        if (profile is null ||
            (viewerUserId is { } viewer && viewer != profile.UserId && await _dbContext.HasBlockedAsync(profile.UserId, viewer)))
        {
            return Result.Failure<ProfileResponse>("This profile could not be found.", "PROFILE_NOT_FOUND");
        }

        if (viewerUserId is { } viewerId && viewerId != profile.UserId)
        {
            await RecordProfileViewAsync(profile, viewerId);
        }

        return Result.Success(await ToResponseAsync(profile, viewerUserId));
    }

    /// A paid member opening the full profile of someone whose request is waiting on them
    /// tells the requester (once per request). Only this full-profile fetch counts — request
    /// cards are built from summaries and never trigger it.
    private async Task RecordProfileViewAsync(Profile requesterProfile, Guid viewerUserId)
    {
        var pending = await _dbContext.ProfileConnectionRequests.FirstOrDefaultAsync(r =>
            r.RequesterUserId == requesterProfile.UserId && r.TargetUserId == viewerUserId && r.Status == ConnectionStatus.Sent);
        if (pending is null)
        {
            return;
        }

        var viewerProfile = await _dbContext.Profiles.FirstOrDefaultAsync(p => p.UserId == viewerUserId);
        if (viewerProfile is not { IsGold: true } || !pending.MarkViewedByTarget())
        {
            return;
        }

        // A simultaneous view (or a response to the request) saved first: it owns the event.
        if (!await TrySaveRequestChangeAsync())
        {
            return;
        }

        await _notifier.ProfileViewedAsync(requesterProfile, viewerProfile);
    }

    public async Task<Result<ProfileResponse>> CreateAsync(Guid userId, CreateProfileRequest request)
    {
        var existing = await _dbContext.Profiles.FirstOrDefaultAsync(p => p.UserId == userId);
        if (existing is not null)
        {
            return Result.Failure<ProfileResponse>("Profile already exists for this user.", "PROFILE_EXISTS");
        }

        var validationError = ProfileValidator.Validate(request.FirstName, request.LastName, request.DateOfBirth);
        if (validationError is not null)
        {
            return Result.Failure<ProfileResponse>(validationError, "VALIDATION_ERROR");
        }

        var profile = Profile.CreateBlank(userId, request.FirstName.Trim(), request.LastName.Trim(), request.DateOfBirth);
        _dbContext.Profiles.Add(profile);
        await _dbContext.SaveChangesAsync();

        return Result.Success(await ToResponseAsync(profile, userId));
    }

    public async Task<Result<ProfileResponse>> UpdateAsync(Guid userId, UpdateProfileRequest request)
    {
        var profile = await LoadProfileAsync(p => p.UserId == userId);
        if (profile is null)
        {
            return Result.Failure<ProfileResponse>("Profile not found.", "PROFILE_NOT_FOUND");
        }

        var validationError = ProfileValidator.Validate(
            request.FirstName, request.LastName, request.DateOfBirth,
            request.Photos?.Select(p => p.Uri), request.Family?.SiblingCount, request.Contact?.PhoneNumber);
        if (validationError is not null)
        {
            return Result.Failure<ProfileResponse>(validationError, "VALIDATION_ERROR");
        }

        if (request.DateOfBirth is { } dateOfBirth)
        {
            profile.UpdateDateOfBirth(dateOfBirth);
        }

        profile.UpdateBasics(
            request.FirstName?.Trim() ?? profile.FirstName,
            request.LastName?.Trim() ?? profile.LastName,
            request.ManagedBy ?? profile.ManagedBy,
            request.AboutMe ?? profile.AboutMe,
            request.Hobbies ?? profile.Hobbies,
            request.Interests ?? profile.Interests);

        // Self-managed profile: the profile name is the account holder's own name, so keep the
        // account name in step (the reverse of AccountService.UpdateAccountAsync). Not for a
        // parent/guardian-managed profile, where the account belongs to someone else.
        if ((request.FirstName is not null || request.LastName is not null)
            && profile.ManagedBy is null or ManagedBy.Self)
        {
            var owner = await _userManager.FindByIdAsync(userId.ToString());
            if (owner is not null && (owner.FirstName != profile.FirstName || owner.LastName != profile.LastName))
            {
                owner.UpdateName(profile.FirstName, profile.LastName);
                await _userManager.UpdateAsync(owner);
            }
        }

        if (request.BasicInfo is { } basicInfo)
        {
            profile.UpdateBasicInfo(BasicInfo.Create(
                basicInfo.Gender ?? profile.BasicInfo.Gender,
                basicInfo.Race ?? profile.BasicInfo.Race,
                basicInfo.Religion ?? profile.BasicInfo.Religion,
                basicInfo.Caste ?? profile.BasicInfo.Caste,
                basicInfo.MaritalStatus ?? profile.BasicInfo.MaritalStatus,
                basicInfo.HeightLabel ?? profile.BasicInfo.HeightLabel));
        }

        if (request.Education is { } education)
        {
            profile.UpdateEducation(Education.Create(
                education.Qualification ?? profile.Education.Qualification,
                education.QualificationStatus ?? profile.Education.QualificationStatus));
        }

        if (request.Profession is { } profession)
        {
            profile.UpdateProfession(Profession.Create(
                profession.JobStatus ?? profile.Profession.JobStatus,
                profession.Occupation ?? profile.Profession.Occupation,
                profession.IncomeRange ?? profile.Profession.IncomeRange));
        }

        if (request.Residency is { } residency)
        {
            profile.UpdateResidency(Residency.Create(
                residency.City ?? profile.Residency.City,
                residency.District ?? profile.Residency.District,
                residency.Country ?? profile.Residency.Country));
        }

        if (request.Family is { } family)
        {
            var updatedFamily = Family.Create(
                family.FatherOccupation ?? profile.Family.FatherOccupation,
                family.MotherOccupation ?? profile.Family.MotherOccupation,
                family.SiblingCount ?? profile.Family.SiblingCount);

            var siblings = family.Siblings?.Select(s => (s.Relationship, s.MaritalStatus, s.Occupation))
                ?? profile.Siblings.Select(s => (s.Relationship, s.MaritalStatus, s.Occupation));

            profile.UpdateFamily(updatedFamily, siblings);
        }

        if (request.Lifestyle is { } lifestyle)
        {
            profile.UpdateLifestyle(Lifestyle.Create(
                lifestyle.Smoking ?? profile.Lifestyle.Smoking,
                lifestyle.Alcohol ?? profile.Lifestyle.Alcohol));
        }

        if (request.Assets is { } assets)
        {
            profile.UpdateAssets(Assets.Create(assets.Status ?? profile.Assets.Status));
        }

        if (request.Photos is { } photos)
        {
            profile.ReplacePhotos(photos.Select(p => (p.Uri, p.IsBlurred)));
        }

        if (request.Contact is { } contact)
        {
            profile.UpdateContact(
                contact.PhoneNumber ?? profile.ContactPhoneNumber,
                contact.ShowToConnections ?? profile.ShowContactToConnections);
        }

        await _dbContext.SaveChangesAsync();

        return Result.Success(await ToResponseAsync(profile, userId));
    }

    public async Task<Result<PhotoUploadResponse>> UploadPhotoAsync(Guid userId, IFormFile file)
    {
        if (file.Length == 0)
        {
            return Result.Failure<PhotoUploadResponse>("The uploaded file is empty.", "EMPTY_FILE");
        }

        if (file.Length > MaxPhotoBytes)
        {
            return Result.Failure<PhotoUploadResponse>("Photos must be 5MB or smaller.", "FILE_TOO_LARGE");
        }

        if (!AllowedPhotoContentTypes.Contains(file.ContentType))
        {
            return Result.Failure<PhotoUploadResponse>("Only JPEG, PNG, or WebP photos are allowed.", "UNSUPPORTED_FILE_TYPE");
        }

        var extension = file.ContentType switch
        {
            "image/png" => ".png",
            "image/webp" => ".webp",
            _ => ".jpg"
        };
        var key = $"profiles/{userId}/{Guid.NewGuid()}{extension}";

        await using var stream = file.OpenReadStream();
        var uri = await _objectStorage.UploadAsync(stream, key, file.ContentType);

        return Result.Success(new PhotoUploadResponse(uri));
    }

    public async Task<Result<ProfileResponse>> SendConnectionRequestAsync(Guid profileId, Guid requesterUserId)
    {
        var target = await LoadProfileAsync(p => p.Id == profileId);
        if (target is null)
        {
            return Result.Failure<ProfileResponse>("This profile could not be found.", "PROFILE_NOT_FOUND");
        }

        if (target.UserId == requesterUserId)
        {
            return Result.Failure<ProfileResponse>("You cannot send a request to yourself.", "INVALID_TARGET");
        }

        if (await _dbContext.GetBlockErrorAsync(requesterUserId, target.UserId) is { } sendBlocked)
        {
            return Result.Failure<ProfileResponse>(sendBlocked.Message, sendBlocked.Code);
        }

        var (forward, reverse) = await _dbContext.LoadRequestPairAsync(requesterUserId, target.UserId);

        // Which notification (if any) this send produces, decided alongside the state change.
        var outcome = SendOutcome.None;

        if (forward is { Status: ConnectionStatus.Accepted } || reverse is { Status: ConnectionStatus.Accepted })
        {
            // Already connected (in either direction) — nothing to send. Creating a new
            // forward row here would make the viewer's status read "sent" instead of "connected".
        }
        else if (reverse is not null)
        {
            // They already asked to connect with us: still waiting (Sent), or we declined them
            // earlier (Declined) and have now changed our mind. Either way, sending a request
            // back completes the match on their row instead of opening a second, crossed
            // request that neither side's status would show properly.
            reverse.Accept();
            outcome = SendOutcome.CompletedTheirRequest;
        }
        else if (forward is null)
        {
            _dbContext.ProfileConnectionRequests.Add(ProfileConnectionRequest.Create(requesterUserId, target.UserId));
            outcome = SendOutcome.NewRequest;
        }
        else if (forward.Status == ConnectionStatus.Declined)
        {
            if (forward.IsBlocked)
            {
                return Result.Failure<ProfileResponse>(
                    "This profile has declined your request too many times. You can no longer send them a request.",
                    "REQUEST_BLOCKED");
            }

            // Reuses the same row (the unique index allows only one per requester/target pair)
            // so DeclineCount keeps accumulating across resends.
            forward.Resend();
            outcome = SendOutcome.NewRequest;
        }

        if (!await TrySaveRequestChangeAsync())
        {
            // A simultaneous change to this pair won (e.g. a double-tapped send, or they sent
            // or responded at the same moment). Nothing of ours was saved, so nothing to
            // notify: answer with the pair's state as it now stands.
            return Result.Success(await ToResponseAsync(target, requesterUserId));
        }

        if (outcome != SendOutcome.None &&
            await _dbContext.Profiles.FirstOrDefaultAsync(p => p.UserId == requesterUserId) is { } requester)
        {
            if (outcome == SendOutcome.NewRequest)
            {
                await _notifier.RequestReceivedAsync(requester, target);
            }
            else
            {
                // Sending back to someone whose request was waiting accepts theirs: they are
                // the original requester being told their request was accepted.
                await _notifier.RequestAcceptedAsync(requester: target, target: requester);
            }
        }

        return Result.Success(await ToResponseAsync(target, requesterUserId));
    }

    /// Saves a change to a connection request, returning false (with the change discarded)
    /// when a simultaneous change to the same pair was saved first: the request's Version
    /// moved on, or a parallel send already inserted the pair's row (unique index).
    private async Task<bool> TrySaveRequestChangeAsync()
    {
        try
        {
            await _dbContext.SaveChangesAsync();
            return true;
        }
        catch (DbUpdateException ex) when (
            ex is DbUpdateConcurrencyException ||
            ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            _dbContext.ChangeTracker.Clear();
            return false;
        }
    }

    private enum SendOutcome
    {
        None,
        NewRequest,
        CompletedTheirRequest
    }

    public async Task<Result<ProfileResponse>> CancelConnectionRequestAsync(Guid profileId, Guid requesterUserId)
    {
        var target = await LoadProfileAsync(p => p.Id == profileId);
        if (target is null)
        {
            return Result.Failure<ProfileResponse>("This profile could not be found.", "PROFILE_NOT_FOUND");
        }

        var forward = await _dbContext.ProfileConnectionRequests
            .FirstOrDefaultAsync(r => r.RequesterUserId == requesterUserId && r.TargetUserId == target.UserId && r.Status == ConnectionStatus.Sent);
        if (forward is not null)
        {
            if (forward.DeclineCount > 0)
            {
                // A resend of a previously declined request: keep the row (and its
                // DeclineCount) so cancelling can't be used to reset the block counter.
                forward.Withdraw();
            }
            else
            {
                _dbContext.ProfileConnectionRequests.Remove(forward);
            }

            // If the target responded at the same moment, their response stands; the
            // response below reports it.
            await TrySaveRequestChangeAsync();
        }

        return Result.Success(await ToResponseAsync(target, requesterUserId));
    }

    public async Task<Result<ProfileResponse>> ToggleFavouriteAsync(Guid profileId, Guid userId)
    {
        var target = await LoadProfileAsync(p => p.Id == profileId);
        if (target is null)
        {
            return Result.Failure<ProfileResponse>("This profile could not be found.", "PROFILE_NOT_FOUND");
        }

        // The response always reports isFavourite=false for your own profile, so a saved
        // self-favourite would be invisible yet still show up in the favourites list.
        if (target.UserId == userId)
        {
            return Result.Failure<ProfileResponse>("You cannot save your own profile.", "INVALID_TARGET");
        }

        if (await _dbContext.GetBlockErrorAsync(userId, target.UserId) is { } favouriteBlocked)
        {
            return Result.Failure<ProfileResponse>(favouriteBlocked.Message, favouriteBlocked.Code);
        }

        var existing = await _dbContext.ProfileFavourites
            .FirstOrDefaultAsync(f => f.UserId == userId && f.TargetProfileId == profileId);

        if (existing is not null)
        {
            _dbContext.ProfileFavourites.Remove(existing);
        }
        else
        {
            _dbContext.ProfileFavourites.Add(ProfileFavourite.Create(userId, profileId));
        }

        await _dbContext.SaveChangesAsync();
        return Result.Success(await ToResponseAsync(target, userId));
    }

    public async Task<Result<IReadOnlyList<ConnectionRequestResponse>>> GetSentRequestsAsync(Guid userId)
    {
        var blocked = await _dbContext.BlockedPeerIdsAsync(userId);
        var requests = await _dbContext.ProfileConnectionRequests
            .Where(r => r.RequesterUserId == userId && !blocked.Contains(r.TargetUserId))
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync();

        var responses = new List<ConnectionRequestResponse>();
        foreach (var request in requests)
        {
            var otherParty = await LoadProfileAsync(p => p.UserId == request.TargetUserId);
            if (otherParty is null) continue;

            responses.Add(new ConnectionRequestResponse(
                request.Id,
                await SummaryAsync(otherParty),
                MapSentStatus(request),
                request.CreatedAt,
                ProfileConnectionRequest.DefaultMessage));
        }

        return Result.Success<IReadOnlyList<ConnectionRequestResponse>>(responses);
    }

    public async Task<Result<IReadOnlyList<ConnectionRequestResponse>>> GetReceivedRequestsAsync(Guid userId)
    {
        var blocked = await _dbContext.BlockedPeerIdsAsync(userId);
        var requests = await _dbContext.ProfileConnectionRequests
            .Where(r => r.TargetUserId == userId && !blocked.Contains(r.RequesterUserId))
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync();

        var responses = new List<ConnectionRequestResponse>();
        foreach (var request in requests)
        {
            var otherParty = await LoadProfileAsync(p => p.UserId == request.RequesterUserId);
            if (otherParty is null) continue;

            responses.Add(new ConnectionRequestResponse(
                request.Id,
                await SummaryAsync(otherParty),
                MapReceivedStatus(request.Status),
                request.CreatedAt,
                ProfileConnectionRequest.DefaultMessage));
        }

        return Result.Success<IReadOnlyList<ConnectionRequestResponse>>(responses);
    }

    public Task<Result<ConnectionRequestResponse>> AcceptRequestAsync(Guid requestId, Guid userId) =>
        RespondToRequestAsync(requestId, userId, accept: true);

    public Task<Result<ConnectionRequestResponse>> DeclineRequestAsync(Guid requestId, Guid userId) =>
        RespondToRequestAsync(requestId, userId, accept: false);

    private async Task<Result<ConnectionRequestResponse>> RespondToRequestAsync(Guid requestId, Guid userId, bool accept)
    {
        var request = await _dbContext.ProfileConnectionRequests.FirstOrDefaultAsync(r => r.Id == requestId);
        if (request is null)
        {
            return Result.Failure<ConnectionRequestResponse>("This request could not be found.", "REQUEST_NOT_FOUND");
        }

        if (request.TargetUserId != userId)
        {
            return Result.Failure<ConnectionRequestResponse>("You cannot respond to this request.", "FORBIDDEN");
        }

        if (!request.IsPending)
        {
            return Result.Failure<ConnectionRequestResponse>(
                "You have already responded to this request.", "REQUEST_NOT_PENDING");
        }

        // Declining stays possible across a block (it only removes contact); accepting doesn't.
        if (accept && await _dbContext.GetBlockErrorAsync(userId, request.RequesterUserId) is { } acceptBlocked)
        {
            return Result.Failure<ConnectionRequestResponse>(acceptBlocked.Message, acceptBlocked.Code);
        }

        if (accept)
        {
            request.Accept();
        }
        else
        {
            request.Decline();
        }

        // Two responses at once (double tap, two devices): only the first is saved, and only
        // it notifies the requester. The other gets the same answer as a late repeat.
        if (!await TrySaveRequestChangeAsync())
        {
            return Result.Failure<ConnectionRequestResponse>(
                "You have already responded to this request.", "REQUEST_NOT_PENDING");
        }

        var requester = await LoadProfileAsync(p => p.UserId == request.RequesterUserId);
        if (requester is null)
        {
            return Result.Failure<ConnectionRequestResponse>("This profile could not be found.", "PROFILE_NOT_FOUND");
        }

        if (await _dbContext.Profiles.FirstOrDefaultAsync(p => p.UserId == userId) is { } responder)
        {
            if (accept)
            {
                await _notifier.RequestAcceptedAsync(requester, responder);
            }
            else
            {
                await _notifier.RequestDeclinedAsync(requester, responder);
            }
        }

        return Result.Success(new ConnectionRequestResponse(
            request.Id, await SummaryAsync(requester), MapReceivedStatus(request.Status), request.CreatedAt,
            ProfileConnectionRequest.DefaultMessage));
    }

    public async Task<Result<IReadOnlyList<ProfileSummaryResponse>>> GetFavouritesAsync(Guid userId)
    {
        var blocked = await _dbContext.BlockedPeerIdsAsync(userId);
        var favourites = await _dbContext.ProfileFavourites
            .Where(f => f.UserId == userId)
            .OrderByDescending(f => f.CreatedAt)
            .ToListAsync();

        var responses = new List<ProfileSummaryResponse>();
        foreach (var favourite in favourites)
        {
            var target = await LoadProfileAsync(p => p.Id == favourite.TargetProfileId);
            if (target is not null && blocked.Contains(target.UserId)) continue;
            if (target is null) continue;

            responses.Add(await SummaryAsync(target));
        }

        return Result.Success<IReadOnlyList<ProfileSummaryResponse>>(responses);
    }

    private static string MapSentStatus(ProfileConnectionRequest request) => request.Status switch
    {
        ConnectionStatus.Accepted => "accepted",
        ConnectionStatus.Declined when request.IsBlocked => "blocked",
        ConnectionStatus.Declined => "declined",
        _ => "sent"
    };

    private static string MapReceivedStatus(ConnectionStatus status) => status switch
    {
        ConnectionStatus.Accepted => "accepted",
        ConnectionStatus.Declined => "declined",
        _ => "pending"
    };

    private async Task<ProfileSummaryResponse> SummaryAsync(Profile profile)
    {
        var lastActiveAt = await _dbContext.Users.Where(u => u.Id == profile.UserId).Select(u => u.LastActiveAt).FirstOrDefaultAsync();
        return ProfileSummaryMapper.ToSummary(profile, lastActiveAt);
    }

    private Task<Profile?> LoadProfileAsync(System.Linq.Expressions.Expression<Func<Profile, bool>> predicate) =>
        _dbContext.Profiles
            .Include(p => p.Siblings)
            .Include(p => p.Photos)
            .FirstOrDefaultAsync(predicate);

    /// Both directions are considered together (older data can hold a row each way): an
    /// accepted row in either direction wins, then a request waiting on the viewer, then the
    /// viewer's own request, then the other side's declined one.
    private static string GetRelationshipStatus(ProfileConnectionRequest? forward, ProfileConnectionRequest? reverse)
    {
        if (forward is { Status: ConnectionStatus.Accepted } || reverse is { Status: ConnectionStatus.Accepted })
        {
            return "connected";
        }

        if (reverse is { Status: ConnectionStatus.Sent })
        {
            return "pending";
        }

        if (forward is not null)
        {
            return forward.Status switch
            {
                ConnectionStatus.Declined when forward.IsBlocked => "blocked",
                ConnectionStatus.Declined => "declined",
                _ => "sent"
            };
        }

        return reverse is not null ? "declined" : "none";
    }

    private async Task<ProfileResponse> ToResponseAsync(Profile profile, Guid? viewerUserId)
    {
        var isOwnProfile = viewerUserId == profile.UserId;
        var viewerId = isOwnProfile ? null : viewerUserId;

        var (forward, reverse) = viewerId is { } v
            ? await _dbContext.LoadRequestPairAsync(v, profile.UserId)
            : (null, null);
        var connection = ConnectionRules.ToConnectionInfo(forward, reverse);
        var viewerIsPaid = isOwnProfile ? profile.IsGold : viewerId is { } paidCheck && await _dbContext.IsPaidAsync(paidCheck);

        var access = ProfileAccessPolicy.Evaluate(new AccessContext(
            isOwnProfile,
            viewerIsPaid,
            profile.IsGold,
            connection.IsConnected,
            connection.OwnerIsRequester,
            OwnerSharesContact: profile.ShowContactToConnections && !string.IsNullOrWhiteSpace(profile.ContactPhoneNumber)));

        var isFavourite = viewerId is { } favViewer && await _dbContext.ProfileFavourites
            .AnyAsync(f => f.UserId == favViewer && f.TargetProfileId == profile.Id);
        var relationshipStatus = viewerId.HasValue ? GetRelationshipStatus(forward, reverse) : "none";

        var owner = await _userManager.FindByIdAsync(profile.UserId.ToString());
        var emailVerified = owner?.EmailConfirmed ?? false;
        var isBlocked = viewerId is { } blockViewer && await _dbContext.HasBlockedAsync(blockViewer, profile.UserId);

        var detailsUnlocked = access.Details == AccessState.Unlocked;
        var privatePhotosUnlocked = access.PrivatePhotos == AccessState.Unlocked;

        return new ProfileResponse(
            profile.Id,
            profile.UserId,
            profile.FirstName,
            profile.LastName,
            profile.Photos
                .OrderBy(p => p.Order)
                .Select(p => p.IsBlurred && !privatePhotosUnlocked
                    ? new PhotoResponse(null, true, true)
                    : new PhotoResponse(p.Uri, p.IsBlurred, false))
                .ToList(),
            profile.CalculateAge(),
            profile.Residency.City,
            Presence.Label(owner?.LastActiveAt),
            profile.ManagedBy,
            isFavourite,
            relationshipStatus,
            new BasicInfoResponse(
                profile.BasicInfo.Gender,
                profile.BasicInfo.Race,
                profile.BasicInfo.Religion,
                profile.BasicInfo.Caste,
                profile.CalculateMaskedDateOfBirth(),
                profile.BasicInfo.MaritalStatus,
                profile.BasicInfo.HeightLabel),
            new EducationResponse(profile.Education.Qualification, profile.Education.QualificationStatus),
            new ProfessionResponse(profile.Profession.JobStatus, profile.Profession.Occupation, profile.Profession.IncomeRange),
            new ResidencyResponse(profile.Residency.City, profile.Residency.District, profile.Residency.Country),
            detailsUnlocked
                ? new FamilyResponse(
                    profile.Family.FatherOccupation,
                    profile.Family.MotherOccupation,
                    profile.Family.SiblingCount,
                    profile.Siblings.Select(s => new SiblingResponse(s.Relationship, s.MaritalStatus, s.Occupation)).ToList())
                : null,
            detailsUnlocked ? new LifestyleResponse(profile.Lifestyle.Smoking, profile.Lifestyle.Alcohol) : null,
            detailsUnlocked ? new AssetsResponse(profile.Assets.Status) : null,
            profile.Hobbies,
            profile.Interests,
            new VerificationResponse(
                profile.Verification.PhoneVerified,
                emailVerified,
                profile.Verification.IdentityVerified,
                profile.Verification.PhotoVerified,
                profile.Verification.ProfessionVerified,
                profile.Verification.EducationVerified),
            profile.AboutMe,
            profile.IsGold,
            Presence.IsOnline(owner?.LastActiveAt),
            isBlocked,
            access.Contact == AccessState.Unlocked ? profile.ContactPhoneNumber : null,
            isOwnProfile ? profile.ShowContactToConnections : null,
            new ProfileAccessResponse(viewerIsPaid, access.Details, access.PrivatePhotos, access.Contact, access.Messaging));
    }
}
