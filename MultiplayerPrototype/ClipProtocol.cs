using System.Buffers.Binary;
using TrackAttack.Multiplayer;

namespace MultiplayerPrototype;

public static class ClipProtocol
{
    public static async Task WriteLengthAsync(Stream stream, int length, CancellationToken cancellationToken)
    {
        ValidateLength(length);
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, length);
        await stream.WriteAsync(header, cancellationToken);
    }

    public static async Task<int> ReadLengthAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, cancellationToken);
        int length = BinaryPrimitives.ReadInt32BigEndian(header);
        ValidateLength(length);
        return length;
    }

    private static void ValidateLength(int length)
    {
        if (length is < 1 or > AudioClip.MaximumSamples)
            throw new InvalidDataException("Invalid clip length.");
    }
}
