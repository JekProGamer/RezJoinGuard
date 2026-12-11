# RezJoinGuard

Connection-abuse monitoring for the RezTop CS2 server, built for CounterStrikeSharp and .NET 10.

## Current status: 0.1.0 — monitoring only

The first version observes CounterStrikeSharp connection lifecycle callbacks and records unusually frequent connection attempts by source IP.

**It does not block, delay, kick, or ban anyone.** This is intentional: the CounterStrikeSharp `OnClientConnect` listener is a notification callback, not a pre-UDP firewall hook. Blocking at this stage must not be presented as protection against packets that already reached SteamNetworkingSockets.

### Initial detection defaults

- Observation window: 10 seconds
- Suspicion threshold: 8 observed connection callbacks from one IP in that window
- Monitoring cooldown marker: 60 seconds
- No automatic punishment or connection rejection

These are conservative starting values and must be tuned against real server logs. Shared NAT addresses can represent many legitimate players, so IP-only detection must never be treated as proof of abuse.

## Architecture

### Layer 1 — CounterStrikeSharp

Tracks connection lifecycle events and produces diagnostics. This layer can detect repeated connection callbacks, but it cannot filter raw UDP traffic before the game/Steam networking stack processes it.

### Layer 2 — host/network protection (planned)

A separate host-level component may collect packet and socket statistics and integrate with provider-side DDoS protection. Any firewall enforcement must be designed separately, tested in report-only mode, and include an automatic rollback path. Do not install generic rate-limit rules on UDP/27015 without validating the actual CS2/Steam networking path; overly broad rules can break legitimate players.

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

Do not deploy this initial monitoring build during an active attack as a substitute for upstream DDoS mitigation.

## Next steps

1. Confirm the exact CounterStrikeSharp package/API version installed on the server.
2. Build against that API and test on a staging server.
3. Add structured diagnostics that correlate connection callbacks with OS UDP counters and server logs.
4. Design host-level mitigation only after identifying whether the traffic is reaching the VDS network interface and saturating its link.
