using System.Net;
using CounterStrikeSharp.API.Core;

namespace RezJoinGuard;

/// <summary>
/// Initial monitoring-only implementation.
/// It observes connection lifecycle callbacks; it does not inspect or filter UDP packets.
/// </summary>
public sealed class RezJoinGuardPlugin : BasePlugin
{
    private const int WindowSeconds = 10;
    private const int MaxAttemptsPerWindow = 8;
    private const int CooldownSeconds = 60;
    private const int MaxTrackedAddresses = 4096;
    private static readonly TimeSpan StateRetention = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromSeconds(30);

    private readonly Dictionary<string, IpState> _statesByIp = new(StringComparer.Ordinal);
    private readonly object _sync = new();
    private DateTimeOffset _lastCleanup = DateTimeOffset.MinValue;

    public override string ModuleName => "RezJoinGuard";
    public override string ModuleVersion => "0.1.0";
    public override string ModuleAuthor => "JekProGamer";
    public override string ModuleDescription => "Connection-rate monitoring for RezTop CS2 servers";

    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnClientConnect>(OnClientConnect);

        Logger.LogInformation(
            "[RezJoinGuard] Loaded v{Version}. Monitoring-only mode; no connections are blocked.",
            ModuleVersion);
    }

    private void OnClientConnect(int playerSlot, string playerName, string ipAddress)
    {
        var ip = NormalizeIp(ipAddress);
        if (ip is null)
        {
            Logger.LogDebug("[RezJoinGuard] Connection observed with an unparsed address.");
            return;
        }

        var now = DateTimeOffset.UtcNow;
        int attemptCount;
        DateTimeOffset? cooldownUntil;

        lock (_sync)
        {
            CleanupIfNeeded(now);

            if (!_statesByIp.TryGetValue(ip, out var state))
            {
                // Never let a stream of unique source addresses grow memory without a bound.
                if (_statesByIp.Count >= MaxTrackedAddresses)
                {
                    Logger.LogWarning(
                        "[RezJoinGuard] Tracking capacity reached ({Capacity}); new address omitted from rate tracking.",
                        MaxTrackedAddresses);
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

            if (state.CooldownUntil is { } existingUntil && existingUntil > now)
            {
                cooldownUntil = existingUntil;
            }
            else
            {
                cooldownUntil = null;

                if (state.Attempts.Count >= MaxAttemptsPerWindow)
                    state.CooldownUntil = now.AddSeconds(CooldownSeconds);
            }

            attemptCount = state.Attempts.Count;
            cooldownUntil ??= state.CooldownUntil;
        }

        if (cooldownUntil is { } until && until > now)
        {
            Logger.LogWarning(
                "[RezJoinGuard] {Count} attempts from {Address} in {Window}s. " +
                "60-second monitoring marker active (until {Until:O}); no block was applied.",
                attemptCount,
                ip,
                WindowSeconds,
                until);
        }
        else
        {
            Logger.LogDebug(
                "[RezJoinGuard] Connection observed from {Address} (slot {Slot}, name {Name}).",
                ip,
                playerSlot,
                playerName);
        }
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

        // Handle IPv4:port without treating IPv6 colons as a port separator.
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
}
