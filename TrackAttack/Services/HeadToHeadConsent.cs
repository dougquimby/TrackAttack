using TrackAttack.Models;
using TrackAttack.Multiplayer;

namespace TrackAttack.Services;

internal sealed record HeadToHeadRequest(Guid Id, long SongEpoch, HeadToHeadPlayer Requester, HeadToHeadAction Action);

/// <summary>Tracks a single vote requiring the other player's agreement.</summary>
internal sealed class HeadToHeadConsent
{
    public HeadToHeadRequest? Pending { get; private set; }

    public HeadToHeadRequest Request(long songEpoch, HeadToHeadPlayer requester, HeadToHeadAction action)
    {
        if (songEpoch < 1) throw new ArgumentOutOfRangeException(nameof(songEpoch));
        if (!Enum.IsDefined(requester)) throw new ArgumentOutOfRangeException(nameof(requester));
        if (!Enum.IsDefined(action)) throw new ArgumentOutOfRangeException(nameof(action));
        if (Pending is not null) throw new InvalidOperationException("Another request is already pending.");
        return Pending = new HeadToHeadRequest(Guid.NewGuid(), songEpoch, requester, action);
    }

    public bool TryResolve(Guid id, long songEpoch, HeadToHeadPlayer responder, out HeadToHeadRequest? request)
    {
        if (!Enum.IsDefined(responder)) throw new ArgumentOutOfRangeException(nameof(responder));
        request = null;
        if (Pending is not { } pending || pending.Id != id || pending.SongEpoch != songEpoch
            || pending.Requester == responder)
            return false;
        request = pending;
        Pending = null;
        return true;
    }

    public void Cancel() => Pending = null;
}
