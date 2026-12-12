using System.Net;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Entities;
using Microsoft.Extensions.Logging;

namespace RezJoinGuard;

/// <summary>
/// Connection lifecycle and per-IP rate monitoring.
/// This plugin is diagnostic only: it never blocks or changes game traffic.
/// </summary>
public sealed class RezJoinGuardPlugin : BasePlugin
{
    private const int WindowSeconds = 10;
    private const int MaxAttemptsPerWindow = 8;
    private const int CooldownSeconds = 60;
    private const int MaxTrackedAddresses = 4096;

    private static readonly TimeSpan StateRetention = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CapacityWarningInterval = TimeSpan.FromMinutes(1);

    private readonly Dictionary<string, IpState> _statesByIp = new(StringComparer.Ordinal);
    private readonly Dictionary<int, SessionState> _sessionsBySlot = new();
    private readonly HashSet<int> _connectedSlots = new();
    private readonly object _sync = new();

    private DateTimeOffset _lastCleanup = DateTimeOffset.MinValue;
    private DateTimeOffset _lastCapacityWarning = DateTimeOffset.MinValue;
    private long _totalConnectCallbacks;
    private long _totalConnected;
    private long _totalAuthorized;
    private long _totalDisconnected;

    public override string ModuleName => "RezJoinGuard";
    public override string ModuleVersion => "0.2.0";
    public override string ModuleAuthor => "JekProGamer";
    public override string ModuleDescription => "Connection lifecycle and abuse monitoring for RezTop CS2 servers";

    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnClientConnect>(OnClientConnect);
        RegisterListener<Listeners.OnClientConnected>(OnClientConnected);
        RegisterListener<Listeners.OnClientAuthorized>(OnClientAuthorized);
        RegisterListener<Listeners.OnClientDisconnectPost>(OnClientDisconnectPost);

        Logger.LogInformation(
            "[RezJoinGuard] Loaded v{Version}. Monitoring-only mode; no connections are blocked or delayed.",
            ModuleVersion);
    }

    private void OnClientConnect(int playerSlot, string playerName, string ipAddress)
    {
        var now = DateTimeOffset.UtcNow;
        var ip = NormalizeIp(ipAddress);

        lock (_sync)
        {
            _totalConnectCallbacks++;

            if (ip is null)
            {
                _sessionsBySlot[playerSlot] = new SessionState(null, playerName);
                Logger.LogDebug("[RezJoinGuard] Connect callback for slot {Slot}; address could not be parsed.", playerSlot);
                return;
            }

            _sessionsBySlot[playerSlot] = new SessionState(ip, playerName);
            CleanupIfNeeded(now);

            if (!_statesByIp.TryGetValue(ip, out var state))
            {
                if (_statesByIp.Count >= MaxTrackedAddresses)
                {
                    if (now - _lastCapacityWarning >= CapacityWarningInterval)
                    {
                        Logger.LogWarning(
                            "[RezJoinGuard] IP tracking capacity reached ({Capacity}); new addresses are temporarily not rate-tracked.",
                            MaxTrackedAddresses);
                        _lastCapacityWarning = now;
                    }

                    return;
                }

                state = new IpState();
                _statesByIp.Add(ip, state);
            }

            while (state.Attempts.Count > 0 &&
                   (now - state.Attempts.Peek()).TotalSeconds > WindowSeconds)
            {
                state.Attempts.Dequeue();
            }

            state.Attempts.Enqueue(now);
            state.LastSeen = now;

            if (state.CooldownUntil is { } activeUntil && activeUntil > now)
                return;

            if (state.Attempts.Count >= MaxAttemptsPerWindow)
            {
                state.CooldownUntil = now.AddSeconds(CooldownSeconds);
                Logger.LogWarning(
                    "[RezJoinGuard] Suspicious connection rate: {Count} callbacks from {Address} within {Window}s. " +
                    "Monitoring marker active for {Cooldown}s; no block or delay was applied.",
                    state.Attempts.Count,
                    ip,
                    WindowSeconds,
                    CooldownSeconds);
            }
        }
    }

    private void OnClientConnected(int playerSlot)
    {
        int playerCount;
        string? address;
        string? playerName;
        long totalConnectCallbacks;
        long totalAuthorized;
        long totalDisconnected;

        lock (_sync)
        {
            _connectedSlots.Add(playerSlot);
            _totalConnected++;
            playerCount = _connectedSlots.Count;
            totalConnectCallbacks = _totalConnectCallbacks;
            totalAuthorized = _totalAuthorized;
            totalDisconnected = _totalDisconnected;

            if (_sessionsBySlot.TryGetValue(playerSlot, out var session))
            {
                session.ConnectedAt = DateTimeOffset.UtcNow;
                address = session.IpAddress;
                playerName = session.PlayerName;
            }
            else
            {
                address = null;
                playerName = null;
            }
        }

        Logger.LogInformation(
            "[RezJoinGuard] Client connected: {Name}, slot {Slot}, IP {Address}. " +
            "Tracked connected clients {PlayerCount}; totals: connect callbacks {ConnectCallbacks}, " +
            "authorized {Authorized}, disconnected {Disconnected}.",
            playerName ?? "unknown",
            playerSlot,
            address ?? "unknown",
            playerCount,
            totalConnectCallbacks,
            totalAuthorized,
            totalDisconnected);
    }

    private void OnClientAuthorized(int playerSlot, SteamID steamId)
    {
        var steamIdText = steamId.ToString();

        lock (_sync)
        {
            _totalAuthorized++;

            if (_sessionsBySlot.TryGetValue(playerSlot, out var session))
                session.SteamId = steamIdText;
        }

        Logger.LogInformation(
            "[RezJoinGuard] Steam authorization observed: slot {Slot}, SteamID {SteamId}.",
            playerSlot,
            steamIdText);
    }

    private void OnClientDisconnectPost(int playerSlot)
    {
        SessionState? session;
        int playerCount;
        long totalConnectCallbacks;
        long totalConnected;
        long totalAuthorized;
        long totalDisconnected;
        TimeSpan? duration = null;

        lock (_sync)
        {
            _connectedSlots.Remove(playerSlot);
            _totalDisconnected++;
            playerCount = _connectedSlots.Count;
            totalConnectCallbacks = _totalConnectCallbacks;
            totalConnected = _totalConnected;
            totalAuthorized = _totalAuthorized;
            totalDisconnected = _totalDisconnected;

            _sessionsBySlot.Remove(playerSlot, out session);
            if (session?.ConnectedAt is { } connectedAt)
                duration = DateTimeOffset.UtcNow - connectedAt;
        }

        Logger.LogInformation(
            "[RezJoinGuard] Client disconnected: slot {Slot}, IP {Address}, SteamID {SteamId}, " +
            "session {SessionSeconds}s, tracked connected clients {PlayerCount}; totals: callbacks {ConnectCallbacks}, " +
            "connected {Connected}, authorized {Authorized}, disconnected {Disconnected}.",
            playerSlot,
            session?.IpAddress ?? "unknown",
            session?.SteamId ?? "not-authorized",
            duration?.TotalSeconds.ToString("F1") ?? "unknown",
            playerCount,
            totalConnectCallbacks,
            totalConnected,
            totalAuthorized,
            totalDisconnected);
    }

    private void CleanupIfNeeded(DateTimeOffset now)
    {
        if (now - _lastCleanup < CleanupInterval)
            return;

        var expired = _statesByIp
            .Where(entry => now - entry.Value.LastSeen > StateRetention)
            .Select(entry => entry.Key)
            .ToArray();

        foreach (var ip in expired)
            _statesByIp.Remove(ip);

        _lastCleanup = now;
    }

    private static string? NormalizeIp(string rawAddress)
    {
        if (string.IsNullOrWhiteSpace(rawAddress))
            return null;

        var value = rawAddress.Trim();

        if (IPAddress.TryParse(value, out var direct))
            return direct.ToString();

        // Handle [IPv6]:port.
        if (value.StartsWith("[", StringComparison.Ordinal))
        {
            var closingBracket = value.IndexOf(']');
            if (closingBracket > 1 &&
                IPAddress.TryParse(value[1..closingBracket], out var bracketed))
                return bracketed.ToString();
        }

        // Handle IPv4:port without splitting an IPv6 address.
        var lastColon = value.LastIndexOf(':');
        if (lastColon > 0 &&
            value.IndexOf(':') == lastColon &&
            IPAddress.TryParse(value[..lastColon], out var ipv4))
            return ipv4.ToString();

        return null;
    }

    private sealed class IpState
    {
        public Queue<DateTimeOffset> Attempts { get; } = new();
        public DateTimeOffset LastSeen { get; set; }
        public DateTimeOffset? CooldownUntil { get; set; }
    }

    private sealed class SessionState(string? ipAddress, string playerName)
    {
        public string? IpAddress { get; } = ipAddress;
        public string PlayerName { get; } = playerName;
        public DateTimeOffset? ConnectedAt { get; set; }
        public string? SteamId { get; set; }
    }
}
