# RezJoinGuard

Connection-abuse monitoring for the RezTop CS2 server, built for CounterStrikeSharp and .NET 10.

## Current status: 0.2.0 — monitoring only

Version 0.2.0 observes the CounterStrikeSharp connection lifecycle and writes diagnostic logs. It does not block, delay, kick, or ban anyone and does not inspect, shape, or filter gameplay UDP packets.

### Events observed

- `OnClientConnect`: connection callback, source IP, player name, and slot.
- `OnClientConnected`: successful connection notification and tracked connected-client count.
- `OnClientAuthorized`: Steam authorization notification and SteamID.
- `OnClientDisconnectPost`: disconnect notification, known IP/SteamID, session duration, and tracked connected-client count.

The online count and aggregate counters are tracked from the moment the plugin loads. They are not a server-wide historical database, and a hot reload does not reconstruct players who were already online.

### Initial detection defaults

- Observation window: 10 seconds.
- Suspicion threshold: 8 observed connection callbacks from one IP in that window.
- Monitoring marker: 60 seconds.
- IP state is bounded to 4,096 addresses and stale entries are cleaned periodically.
- No automatic punishment, connection rejection, or delay.

The threshold counts connection callbacks, not raw UDP packets and not necessarily completed player sessions. Shared NAT addresses can represent many legitimate players, so IP-only detection is not proof of abuse.

## Architecture and limitations

### Layer 1 — CounterStrikeSharp

Tracks connection lifecycle events, authorized SteamIDs, session observations, and repeated connection callbacks. This is application-level telemetry after the networking stack has already received/processed connection traffic. It is not a pre-UDP firewall hook.

### Layer 2 — host/network monitoring (planned)

A separate host-level monitor may collect Linux interface counters, UDP socket errors, and traffic rates. These are aggregate OS counters and do not reliably identify an attacker by themselves. Any firewall enforcement must be designed separately, tested in report-only mode, and include a rollback path.

Do not install generic rate-limit rules on UDP/27015 without validating the actual CS2/Steam networking path; overly broad rules can break legitimate players. If an attack saturates the provider's upstream link, mitigation must happen at the provider/network edge.

## Build

Requires the .NET 10 SDK.

```bash
dotnet restore
dotnet build -c Release
```

The output assembly is `bin/Release/net10.0/RezJoinGuard.dll`.

## Install (after testing)

Copy the built DLL into:

```
csgo/addons/counterstrikesharp/plugins/RezJoinGuard/
```

Do not deploy this monitoring build on the production server until the GitHub Actions build and a staging test have passed.

## Next steps

1. Confirm the GitHub Actions build for this commit.
2. Test the plugin against the server's installed CounterStrikeSharp API version.
3. Add a lightweight host-side report-only network snapshot, separate from the game plugin.
4. Compare connection logs with Linux UDP/interface counters during normal play and during a real incident.
5. Design mitigation only after the traffic path and provider limits are understood.
