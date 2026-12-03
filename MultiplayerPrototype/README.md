# Direct multiplayer audio prototype

This is a separate, experimental console application, not a multiplayer quiz.
It sends one host-selected MP3 or FLAC clip to one guest over a direct IPv4
TCP connection. Both computers play the clip. There are no guesses, lobby
browser, quiz controls, reconnection, relay, or automatic router configuration.

The clip is decoded locally and encoded as 24 kHz mono mu-law audio (about
192 kbit/s before network overhead). It is limited to 30 seconds; the file,
path, and metadata are not sent. Sound quality and timing are only for this
experiment: there is no clock synchronization or compensation for network
delay, and TCP stalls can interrupt playback.

## Prepare

On the development PC, from the repository root, publish the prototype:

```powershell
dotnet publish .\MultiplayerPrototype\MultiplayerPrototype.csproj -c Release -r win-x64 --self-contained true -o .\publish\multiplayer-prototype
```

Copy the **entire** `publish\multiplayer-prototype` folder to the laptop.
Both computers need 64-bit Windows, an audio output device, and a console.
The published build includes the .NET runtime; the laptop does not need the SDK.
The host needs the music file; the guest does not. Use music you have the
right to share.

## First test: same network

1. Connect both computers to the same network. Find the host's IPv4 address
   using `ipconfig`; use the address for the active network, not `127.0.0.1`.
2. In PowerShell, change to the published folder on the host. For example:

   ```powershell
   .\MultiplayerPrototype.exe host 45821 "C:\Music\Example.mp3" 0 15
   ```

   The last two arguments are the starting position and duration in seconds.
   The host displays a certificate fingerprint and a secret and waits.
3. Send the guest the host's IPv4 address, port, fingerprint, and secret
   through a private, trusted channel. Copy the full fingerprint and secret.
4. On the guest, change to its copy of the published folder and run:

   ```powershell
   .\MultiplayerPrototype.exe join HOST_IPV4 45821 FINGERPRINT SECRET
   ```

   Replace the uppercase placeholders with the actual values. Both should
   hear the clip, then the programs exit. Press Ctrl+C to cancel. To repeat,
   start a new host and use its new fingerprint and secret.

Windows Firewall may ask to allow the host program on the private network.
If it does not connect, check the address, port, firewall, and whether the
network blocks devices from reaching each other. A loopback test on one PC
can use `127.0.0.1` but does not test the network between computers.

## Testing across the internet

The host needs a reachable public IPv4 address and may need a TCP port-forward
to the host PC and a Windows Firewall rule. The guest uses the public address
and forwarded port. Carrier-grade NAT, ISP restrictions, or network policies
can prevent this from working. There is no relay fallback. Remove any temporary
port-forward and firewall rule after testing.

Connections use TLS with a pinned, per-run self-signed certificate and a random
per-run secret. Verify the fingerprint through a trusted channel: anyone who
can replace both invitation details could impersonate the host. The secret
appears in the command line and console; people or software with access to
either computer may be able to read it. Do not share invitations publicly.
Only one connection attempt is accepted per run, so an unexpected connection
can interrupt a test; restart the host to try again.
