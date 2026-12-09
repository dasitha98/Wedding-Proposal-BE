namespace Wedding_Proposal_BE.Features.Profiles.Application;

/// Input rules shared by every path that writes profile fields (self-service create/update
/// and the admin equivalents). Each argument is optional — null means "not being changed".
/// Returns a user-facing error message, or null when the input is valid.
public static class ProfileValidator
{
    public const int MinAge = 18;
    public const int MaxAge = 100;
    public const int MaxNameLength = 50;
    public const int MaxPhotos = 10;
    public const int MaxSiblingCount = 30;
    public const int MaxPhoneLength = 20;
    private const int MinPhoneDigits = 7;
    private const int MaxPhoneDigits = 15; // E.164

    /// contactPhoneNumber: an empty string means "clear it" and is valid.
    public static string? Validate(
        string? firstName = null,
        string? lastName = null,
        DateOnly? dateOfBirth = null,
        IEnumerable<string>? photoUris = null,
        int? siblingCount = null,
        string? contactPhoneNumber = null)
    {
        if (contactPhoneNumber is not null && !IsValidPhoneNumber(contactPhoneNumber))
        {
            return "Please enter a valid contact number (digits, spaces, dashes, brackets and a leading +).";
        }

        if (firstName is not null && (string.IsNullOrWhiteSpace(firstName) || firstName.Trim().Length > MaxNameLength))
        {
            return $"First name is required and must be at most {MaxNameLength} characters.";
        }

        // Last name may be empty: single-name users exist, and Google sign-up creates accounts
        // with an empty last name that the edit screens send back unchanged.
        if (lastName is not null && lastName.Trim().Length > MaxNameLength)
        {
            return $"Last name must be at most {MaxNameLength} characters.";
        }

        if (dateOfBirth is { } dob)
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            if (dob > today.AddYears(-MinAge))
            {
                return $"You must be at least {MinAge} years old.";
            }

            if (dob < today.AddYears(-MaxAge))
            {
                return "Please enter a valid date of birth.";
            }
        }

        if (photoUris is not null)
        {
            var uris = photoUris.ToList();
            if (uris.Count > MaxPhotos)
            {
                return $"A profile can have at most {MaxPhotos} photos.";
            }

            // Photo URIs are rendered by other users' clients, so only plain web URLs are
            // accepted — never javascript:, data:, file: and the like.
            if (!uris.All(IsAllowedPhotoUri))
            {
                return "Photos must be http(s) URLs.";
            }
        }

        if (siblingCount is < 0 or > MaxSiblingCount)
        {
            return $"Sibling count must be between 0 and {MaxSiblingCount}.";
        }

        return null;
    }

    private static bool IsValidPhoneNumber(string phoneNumber)
    {
        var trimmed = phoneNumber.Trim();
        if (trimmed.Length == 0)
        {
            return true;
        }

        if (trimmed.Length > MaxPhoneLength)
        {
            return false;
        }

        var body = trimmed.StartsWith('+') ? trimmed[1..] : trimmed;
        if (!body.All(c => char.IsAsciiDigit(c) || c is ' ' or '-' or '(' or ')'))
        {
            return false;
        }

        var digits = body.Count(char.IsAsciiDigit);
        return digits is >= MinPhoneDigits and <= MaxPhoneDigits;
    }

    /// Absolute http(s) URLs (CDN uploads, external images), or a root-relative path served
    /// by this API ("/uploads/x.jpg") — the clients' toRelativeMediaUrl strips the API origin
    /// before saving, so those must keep working. "//host/x" is protocol-relative, not local.
    private static bool IsAllowedPhotoUri(string uri)
    {
        if (string.IsNullOrWhiteSpace(uri))
        {
            return false;
        }

        if (uri.StartsWith('/') && !uri.StartsWith("//") && !uri.StartsWith("/\\"))
        {
            return true;
        }

        return Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
               && (parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp);
    }
}
