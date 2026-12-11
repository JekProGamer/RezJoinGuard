using System.Collections.Concurrent;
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

    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _attemptsByIp = new();
    private readonly ConcurrentDictionary<int, string> _slotToIp = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _cooldownUntil = new();
    private readonly object _sync = new();

    public override string ModuleName => "RezJoinGuard";
    public override string ModuleVersion => "0.1.0";
    public override string ModuleAuthor => "JekProGamer";
    public override string ModuleDescription => "Connection-rate monitoring for RezTop CS2 servers";

    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnClientConnect>(OnClientConnect);
        RegisterListener<Listeners.OnClientDisconnect>(OnClientDisconnect);

        Logger.LogInformation(
            "[RezJoinGuard] Loaded v{Version}. Monitoring-only mode; no connections are blocked.",
            ModuleVersion);
    }

    private void OnClientConnect(int playerSlot, string playerName, string ipAddress)
    {
        var ip = NormalizeIp(ipAddress);
        if (string.IsNullOrWhiteSpace(ip) || ip == "unknown")
        {
            Logger.LogDebug("[RezJoinGuard] Connection observed with an unparsed address.");
            return;
        }

        _slotToIp[playerSlot] = ip;

        var now = DateTimeOffset.UtcNow;
        Queue<DateTimeOffset> timestamps = _attemptsByIp.GetOrAdd(ip, _ => new Queue<DateTimeOffset>());

        int attemptCount;
        lock (_sync)
        {
            while (timestamps.Count > 0 && (now - timestamps.Peek()).TotalSeconds > WindowSeconds)
                timestamps.Dequeue();

            timestamps.Enqueue(now);
            attemptCount = timestamps.Count;
        }

        if (_cooldownUntil.TryGetValue(ip, out var until) && until > now)
        {
            Logger.LogWarning(
                "[RezJoinGuard] Address {Address} connected during monitoring cooldown ({Remaining}s left). " +
                "Observed only; no block was applied.",
                ip,
                Math.Ceiling((until - now).TotalSeconds));
            return;
        }

        if (attemptCount >= MaxAttemptsPerWindow)
        {
            var newUntil = now.AddSeconds(CooldownSeconds);
            _cooldownUntil[ip] = newUntil;

            Logger.LogWarning(
                "[RezJoinGuard] Suspicious connection rate: {Count} attempts from {Address} within {Window}s. " +
                "Monitoring cooldown recorded for {Cooldown}s; no block was applied.",
                attemptCount,
                ip,
                WindowSeconds,
                CooldownSeconds);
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

    private void OnClientDisconnect(int playerSlot)
    {
        _slotToIp.TryRemove(playerSlot, out _);
    }

    private static string NormalizeIp(string rawAddress)
    {
        if (string.IsNullOrWhiteSpace(rawAddress))
            return "unknown";

        var value = rawAddress.Trim();

        if (IPAddress.TryParse(value, out var direct))
            return direct.ToString();

        // Handle IPv4:port and [IPv6]:port forms without treating IPv6 colons as ports.
        if (value.StartsWith("[", StringComparison.Ordinal))
        {
            var closingBracket = value.IndexOf(']');
            if (closingBracket > 1 &&
                IPAddress.TryParse(value[1..closingBracket], out var bracketed))
                return bracketed.ToString();
        }

        var lastColon = value.LastIndexOf(':');
        if (lastColon > 0 &&
            value.IndexOf(':') == lastColon &&
            IPAddress.TryParse(value[..lastColon], out var ipv4))
            return ipv4.ToString();

        return "unknown";
    }
}
