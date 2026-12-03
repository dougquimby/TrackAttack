using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Security;
using System.Threading.Channels;

namespace TrackAttack.Multiplayer;

public enum MessageKind : byte
{
    State = 1,
    Guess = 2,
    AudioReset = 3,
    Audio = 4,
    Finished = 5,
    Heartbeat = 6,
    GuestIdentity = 7,
    QuizStarting = 8,
    ResultRows = 9,
    ActionRequest = 10,
    ActionResponse = 11,
    HintArtwork = 12,
    Countdown = 13
}

public readonly record struct PeerMessage(MessageKind Kind, byte[] Payload);

/// <summary>Exchanges bounded, ordered frames over an authenticated connection.</summary>
public sealed class PeerConnection : IDisposable
{
    private sealed record Outbound(PeerMessage Message, TaskCompletionSource? Completion);
    public const int MaximumPayloadBytes = 65536;
    private readonly SslStream stream;
    private readonly CancellationTokenSource cancellation = new();
    private readonly Channel<Outbound> outgoing = Channel.CreateBounded<Outbound>(
        new BoundedChannelOptions(64) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private int started;
    private int stopped;
    private long lastReceived = Stopwatch.GetTimestamp();

    public event Action<PeerMessage>? MessageReceived;
    public event Action<Exception?>? Disconnected;

    public PeerConnection(SslStream stream) => this.stream = stream;

    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) != 0)
            throw new InvalidOperationException("The connection is already started.");
        _ = RunAsync();
    }

    /// <summary>Queues a frame without blocking the quiz thread. A congested connection is closed.</summary>
    public bool TrySend(MessageKind kind, byte[] payload)
        => Enqueue(kind, payload, null);

    public async Task SendAndFlushAsync(MessageKind kind, byte[] payload, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!Enqueue(kind, payload, completion))
            throw new IOException("The peer is disconnected.");
        await completion.Task.WaitAsync(cancellationToken);
    }

    private bool Enqueue(MessageKind kind, byte[] payload, TaskCompletionSource? completion)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (!Enum.IsDefined(kind) || payload.Length > MaximumPayloadBytes)
            throw new ArgumentOutOfRangeException(nameof(payload), "Invalid message kind or payload size.");
        if (Volatile.Read(ref stopped) != 0)
            return false;
        if (outgoing.Writer.TryWrite(new Outbound(new PeerMessage(kind, payload), completion)))
            return true;
        Stop(new IOException("The connection could not keep up with outgoing messages."));
        return false;
    }

    private async Task RunAsync()
    {
        var read = ReadAsync(cancellation.Token);
        var write = WriteAsync(cancellation.Token);
        var heartbeat = HeartbeatAsync(cancellation.Token);
        Exception? error = null;
        try
        {
            var completed = await Task.WhenAny(read, write, heartbeat);
            await completed;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ObjectDisposedException or TimeoutException
            or System.Security.Authentication.AuthenticationException)
        {
            error = exception;
        }
        finally
        {
            Stop(error);
            try { await Task.WhenAll(read, write, heartbeat); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception exception) when (exception is IOException or InvalidDataException or ObjectDisposedException or TimeoutException
                or System.Security.Authentication.AuthenticationException) { }
        }
    }

    private async Task ReadAsync(CancellationToken token)
    {
        byte[] header = new byte[5];
        while (true)
        {
            await stream.ReadExactlyAsync(header, token);
            int length = BinaryPrimitives.ReadInt32BigEndian(header);
            var kind = (MessageKind)header[4];
            if (length < 0 || length > MaximumPayloadBytes || !Enum.IsDefined(kind))
                throw new InvalidDataException("The peer sent an invalid frame.");
            var payload = new byte[length];
            await stream.ReadExactlyAsync(payload, token);
            Interlocked.Exchange(ref lastReceived, Stopwatch.GetTimestamp());
            if (kind == MessageKind.Heartbeat)
            {
                if (length != 0) throw new InvalidDataException("Invalid heartbeat.");
                continue;
            }
            MessageReceived?.Invoke(new PeerMessage(kind, payload));
        }
    }

    private async Task HeartbeatAsync(CancellationToken token)
    {
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            if (Stopwatch.GetElapsedTime(Interlocked.Read(ref lastReceived)) > TimeSpan.FromSeconds(15))
                throw new TimeoutException("The peer stopped responding.");
            if (!TrySend(MessageKind.Heartbeat, []))
                return;
        }
    }

    private async Task WriteAsync(CancellationToken token)
    {
        Outbound? current = null;
        try
        {
            await foreach (var outbound in outgoing.Reader.ReadAllAsync(token))
            {
                current = outbound;
                var header = new byte[5];
                BinaryPrimitives.WriteInt32BigEndian(header, outbound.Message.Payload.Length);
                header[4] = (byte)outbound.Message.Kind;
                await stream.WriteAsync(header, token);
                await stream.WriteAsync(outbound.Message.Payload, token);
                outbound.Completion?.TrySetResult();
                current = null;
            }
        }
        finally
        {
            current?.Completion?.TrySetException(new IOException("The peer disconnected before the message was sent."));
            while (outgoing.Reader.TryRead(out var pending))
                pending.Completion?.TrySetException(new IOException("The peer disconnected before the message was sent."));
        }
    }

    private void Stop(Exception? error)
    {
        if (Interlocked.Exchange(ref stopped, 1) != 0)
            return;
        cancellation.Cancel();
        outgoing.Writer.TryComplete();
        stream.Dispose();
        Disconnected?.Invoke(error);
    }

    public void Dispose() => Stop(null);
}
