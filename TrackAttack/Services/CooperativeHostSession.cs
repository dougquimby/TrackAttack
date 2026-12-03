using TrackAttack.Multiplayer;

namespace TrackAttack.Services;

/// <summary>Routes authenticated guest events to the host quiz's synchronization context.</summary>
public sealed class CooperativeHostSession : IDisposable
{
    private readonly DirectHost host;
    private readonly SynchronizationContext context;
    private bool disposed;
    private PeerConnection? identifiedPeer;
    private string? guestName;
    private volatile bool headToHead;

    public event Action<PeerConnection>? GuestConnected;
    public event Action<PeerConnection, Exception?>? GuestDisconnected;
    public event Action<PeerConnection, GuestGuess>? GuessReceived;
    internal event Action<PeerConnection, GuestActionRequest>? ActionRequested;
    internal event Action<PeerConnection, GuestActionResponse>? ActionResponded;
    public event Action<Exception>? ConnectionRejected;
    public event Action<Exception>? ListenerFailed;

    public int Port => host.Port;
    public string Fingerprint => host.Fingerprint;
    public string Secret => host.Secret;
    internal bool IsHeadToHead { get => headToHead; set => headToHead = value; }
    internal int HeadAudioDelayMilliseconds { get; set; }
    public PeerConnection? Current => host.Current;
    /// <summary>Gets whether the current guest has supplied their optional identity.</summary>
    public bool HasIdentifiedGuest => identifiedPeer is not null && ReferenceEquals(host.Current, identifiedPeer);
    /// <summary>Gets the current guest's chosen name, or null if not provided or disconnected.</summary>
    public string? CurrentGuestName => HasIdentifiedGuest ? guestName : null;
    /// <summary>Gets the last identified guest's chosen name, including after a disconnect.</summary>
    public string? MostRecentGuestName => guestName;

    public CooperativeHostSession(int port)
    {
        context = SynchronizationContext.Current
            ?? throw new InvalidOperationException("The cooperative host requires a UI synchronization context.");
        host = new DirectHost(port);
        host.Connected += OnConnected;
        host.Disconnected += (peer, error) => Post(() => GuestDisconnected?.Invoke(peer, error));
        host.ConnectionRejected += error => Post(() => ConnectionRejected?.Invoke(error));
        host.ListenerFailed += error => Post(() => ListenerFailed?.Invoke(error));
        host.Start();
    }

    private void OnConnected(PeerConnection peer)
    {
        bool identified = false;
        var identityReceived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.Disconnected += _ => identityReceived.TrySetResult(false);
        _ = EnforceIdentityTimeoutAsync(peer, identityReceived);
        peer.MessageReceived += message =>
        {
            if (message.Kind == MessageKind.GuestIdentity && !identified)
            {
                var identity = QuizMessages.ReadGuestIdentity(message.Payload);
                if (!identityReceived.TrySetResult(true))
                    throw new InvalidDataException("The guest identity arrived too late.");
                identified = true;
                Post(() =>
                {
                    if (!ReferenceEquals(host.Current, peer)) return;
                    identifiedPeer = peer;
                    guestName = string.IsNullOrWhiteSpace(identity.Name) ? null : identity.Name;
                    GuestConnected?.Invoke(peer);
                });
                return;
            }
            if (!identified)
                throw new InvalidDataException("The guest sent an unexpected message.");
            if (message.Kind == MessageKind.Guess)
            {
                var guess = QuizMessages.ReadGuess(message.Payload);
                Post(() =>
                {
                    if (ReferenceEquals(host.Current, peer))
                        GuessReceived?.Invoke(peer, guess);
                });
                return;
            }
            if (IsHeadToHead && message.Kind == MessageKind.ActionRequest)
            {
                var request = QuizMessages.ReadActionRequest(message.Payload);
                Post(() =>
                {
                    if (ReferenceEquals(host.Current, peer))
                        ActionRequested?.Invoke(peer, request);
                });
                return;
            }
            if (IsHeadToHead && message.Kind == MessageKind.ActionResponse)
            {
                var response = QuizMessages.ReadActionResponse(message.Payload);
                Post(() =>
                {
                    if (ReferenceEquals(host.Current, peer))
                        ActionResponded?.Invoke(peer, response);
                });
                return;
            }
            throw new InvalidDataException("The guest sent an unexpected message.");
        };
    }

    private async Task EnforceIdentityTimeoutAsync(PeerConnection peer, TaskCompletionSource<bool> identityReceived)
    {
        await Task.WhenAny(identityReceived.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        if (!identityReceived.TrySetResult(false) || !ReferenceEquals(host.Current, peer)) return;
        peer.Dispose();
        Post(() => ConnectionRejected?.Invoke(new TimeoutException(
            "The guest did not identify itself. Both players need the same application build.")));
    }

    private void Post(Action action) => context.Post(_ => { if (!disposed) action(); }, null);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        host.Dispose();
    }
}
