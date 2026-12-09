using Profile = Wedding_Proposal_BE.Features.Profiles.Domain.Entities.Profile;

namespace Wedding_Proposal_BE.Features.Profiles.Application.Interfaces;

/// Tells members about connection-request events (in-app, plus SMS where the subscription
/// rules call for it). Best-effort: a delivery failure is logged, never surfaced, so it can't
/// undo or fail the request change that triggered it.
public interface IConnectionNotifier
{
    /// The target received a new (or re-sent) request from the requester.
    Task RequestReceivedAsync(Profile requester, Profile target);

    /// The target accepted the requester's request — the requester is told.
    Task RequestAcceptedAsync(Profile requester, Profile target);

    /// The target declined the requester's request — the requester is told.
    Task RequestDeclinedAsync(Profile requester, Profile target);

    /// The target (a paid member) opened the full profile of someone whose request is
    /// waiting on them — the requester is told.
    Task ProfileViewedAsync(Profile requester, Profile viewer);
}
