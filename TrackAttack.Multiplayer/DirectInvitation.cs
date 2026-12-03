using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;

namespace TrackAttack.Multiplayer;

/// <summary>Connection details shared privately between multiplayer participants.</summary>
/// <param name="Address">The host's guest-facing IPv4 address.</param>
/// <param name="Port">The host's TCP port.</param>
/// <param name="Fingerprint">The host's certificate fingerprint.</param>
/// <param name="Secret">The private invitation secret.</param>
public sealed record DirectInvitation(string Address, int Port, string Fingerprint, string Secret)
{
    /// <summary>Formats the invitation for sharing.</summary>
    /// <returns>The complete private invitation text.</returns>
    public string Format() => $"TrackAttack multiplayer invitation\nHost IPv4 address: {Address}\n"
        + $"Port: {Port}\nCertificate fingerprint: {Fingerprint}\nSecret: {Secret}";

    /// <summary>Validates an invitation without partially applying its fields.</summary>
    /// <param name="text">The copied invitation text.</param>
    /// <param name="invitation">The validated details, if parsing succeeds.</param>
    /// <param name="error">A user-facing explanation if parsing fails.</param>
    /// <returns>Whether all required details were valid.</returns>
    public static bool TryParse(string text, [NotNullWhen(true)] out DirectInvitation? invitation, out string error)
    {
        ArgumentNullException.ThrowIfNull(text);
        invitation = null;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n'))
        {
            int colon = line.IndexOf(':');
            if (colon < 0) continue;
            string key = line[..colon].Trim();
            if (!key.Equals("Host IPv4 address", StringComparison.OrdinalIgnoreCase)
                && !key.Equals("Port", StringComparison.OrdinalIgnoreCase)
                && !key.Equals("Certificate fingerprint", StringComparison.OrdinalIgnoreCase)
                && !key.Equals("Secret", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!fields.TryAdd(key, line[(colon + 1)..].Trim()))
            {
                error = "The invitation contains duplicate connection details.";
                return false;
            }
        }

        if (!fields.TryGetValue("Host IPv4 address", out var addressText)
            || !IPAddress.TryParse(addressText, out var address)
            || address.AddressFamily != AddressFamily.InterNetwork)
        {
            error = "The invitation needs a valid host IPv4 address.";
            return false;
        }
        if (!fields.TryGetValue("Port", out var portText)
            || !int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out int port)
            || port is < 1 or > 65535)
        {
            error = "The invitation needs a valid TCP port.";
            return false;
        }
        if (!fields.TryGetValue("Certificate fingerprint", out var fingerprint) || !IsKey(fingerprint))
        {
            error = "The invitation needs a 64-character hexadecimal certificate fingerprint.";
            return false;
        }
        if (!fields.TryGetValue("Secret", out var secret) || !IsKey(secret))
        {
            error = "The invitation needs a 64-character hexadecimal secret.";
            return false;
        }
        invitation = new DirectInvitation(address.ToString(), port, fingerprint, secret);
        error = string.Empty;
        return true;
    }

    private static bool IsKey(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit);
}
