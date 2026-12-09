namespace Wedding_Proposal_BE.Features.Profiles.Application;

/// Why a viewer can or can't see one gated part of a profile. Serialized camelCase, so the
/// app can pick the right call-to-action: subscribe, wait for the connection, or nothing.
public enum AccessState
{
    Unlocked,
    /// Unlocks once the two members are connected (an accepted request either way).
    ConnectionRequired,
    /// Unlocks once the viewer subscribes (Gold).
    SubscriptionRequired,
    /// The owner hasn't shared it (privacy setting, or nothing to share).
    NotShared
}

/// Everything ProfileAccessPolicy needs to know about a viewer/owner pair.
/// OwnerIsRequester: the owner sent the request that connects (or would connect) the pair.
/// OwnerSharesContact: the owner has a contact number and allows connections to see it.
public readonly record struct AccessContext(
    bool IsOwnProfile,
    bool ViewerIsPaid,
    bool OwnerIsPaid,
    bool IsConnected,
    bool OwnerIsRequester,
    bool OwnerSharesContact);

public record ProfileAccess(AccessState Details, AccessState PrivatePhotos, AccessState Contact, AccessState Messaging);

/// The single source of truth for what one member may see of, and do with, another member's
/// profile. Enforced server-side: ProfileService strips whatever is not Unlocked before the
/// response leaves the API, and MessageService refuses messaging that is not Unlocked.
///
/// Rules (viewer V looking at owner O):
/// - Restricted details (family, lifestyle, assets) and private photos: V is paid AND the pair
///   is connected.
/// - Contact number: the pair is connected, O shares it, AND either V is paid or O is a paid
///   member who sent the request (a paid requester offers their contact to whoever accepts).
/// - Messaging: V is paid AND the pair is connected.
/// Subscription is reported before connection when both are missing, because subscribing is
/// the step the viewer can take — a connection alone would not unlock it.
public static class ProfileAccessPolicy
{
    private static readonly ProfileAccess Owner =
        new(AccessState.Unlocked, AccessState.Unlocked, AccessState.Unlocked, AccessState.NotShared);

    public static ProfileAccess Evaluate(AccessContext context)
    {
        if (context.IsOwnProfile)
        {
            return Owner;
        }

        var premium = PaidAndConnected(context.ViewerIsPaid, context.IsConnected);
        return new ProfileAccess(premium, premium, Contact(context), premium);
    }

    private static AccessState PaidAndConnected(bool viewerIsPaid, bool isConnected) =>
        !viewerIsPaid ? AccessState.SubscriptionRequired
        : !isConnected ? AccessState.ConnectionRequired
        : AccessState.Unlocked;

    private static AccessState Contact(AccessContext context)
    {
        var offeredByPaidRequester = context.OwnerIsPaid && context.OwnerIsRequester;
        if (!context.ViewerIsPaid && !offeredByPaidRequester)
        {
            return AccessState.SubscriptionRequired;
        }

        if (!context.IsConnected)
        {
            return AccessState.ConnectionRequired;
        }

        return context.OwnerSharesContact ? AccessState.Unlocked : AccessState.NotShared;
    }
}
