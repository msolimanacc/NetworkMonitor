using NetworkMonitor.Core.Domain;

namespace NetworkMonitor.Core.Policy;

public sealed record PolicyRuleEntry(
    Guid Id,
    string NormalizedPattern,
    DomainMatchType MatchType,
    RuleAction Action,
    RuleScope Scope,
    Guid? DeviceId,
    Guid? UserId,
    DateTime? ExpiresAtUtc,
    bool IsEnabled);

public sealed record PolicyDeviceEntry(
    Guid Id,
    string? LanIp,
    string? NetBirdIp,
    Guid? OwnerUserId,
    DeviceOverrideMode OverrideMode,
    DateTime? MaintenanceBypassUntilUtc);

public sealed record PolicySnapshot(
    MasterMode MasterMode,
    BlockedResponseMode BlockedResponseMode,
    uint BlockedTtlSeconds,
    IReadOnlyList<string> UpstreamDoHServers,
    IReadOnlyList<string> UpstreamUdpServers,
    IReadOnlyList<string> ProtectedDomains,
    IReadOnlyList<PolicyRuleEntry> GlobalHardBlocks,
    IReadOnlyList<PolicyRuleEntry> GlobalHardAllows,
    IReadOnlyDictionary<Guid, IReadOnlyList<PolicyRuleEntry>> DeviceRules,
    IReadOnlyDictionary<Guid, IReadOnlyList<PolicyRuleEntry>> UserRules,
    IReadOnlyDictionary<string, PolicyDeviceEntry> DevicesByIp)
{
    public static readonly PolicySnapshot Empty = new(
        MasterMode.Strict,
        BlockedResponseMode.ZeroIp,
        5,
        ["https://1.1.1.1/dns-query", "https://9.9.9.9/dns-query"],
        ["1.1.1.1:53", "9.9.9.9:53"],
        [],
        [],
        [],
        new Dictionary<Guid, IReadOnlyList<PolicyRuleEntry>>(),
        new Dictionary<Guid, IReadOnlyList<PolicyRuleEntry>>(),
        new Dictionary<string, PolicyDeviceEntry>(StringComparer.OrdinalIgnoreCase));
}

public sealed record PolicyDecision(
    RuleAction Action,
    string Reason,
    Guid? MatchedRuleId,
    Guid? DeviceId,
    Guid? OwnerUserId);

public static class PolicyEvaluator
{
    public static readonly IReadOnlyList<string> DoHCanaryDomains =
    [
        "use-application-dns.net",
        "mask.icloud.com",
        "mask-h2.icloud.com",
        "_dns.resolver.arpa",
        "dns.google",
        "cloudflare-dns.com",
        "dns.quad9.net"
    ];

    public static string NormalizeDomain(string domain)
    {
        if (string.IsNullOrWhiteSpace(domain)) return string.Empty;
        var norm = domain.Trim().ToLowerInvariant();
        while (norm.StartsWith("*."))
            norm = norm[2..];
        return norm.Trim('.');
    }

    public static bool DomainMatches(string normalizedDomain, string normalizedPattern, DomainMatchType matchType)
    {
        if (string.IsNullOrEmpty(normalizedDomain) || string.IsNullOrEmpty(normalizedPattern))
            return false;

        if (matchType == DomainMatchType.Exact)
            return string.Equals(normalizedDomain, normalizedPattern, StringComparison.Ordinal);

        // Wildcard: exact match OR subdomain boundary (prevents "notexample.com" matching "example.com")
        if (string.Equals(normalizedDomain, normalizedPattern, StringComparison.Ordinal))
            return true;

        return normalizedDomain.Length > normalizedPattern.Length + 1
               && normalizedDomain.EndsWith(normalizedPattern, StringComparison.Ordinal)
               && normalizedDomain[normalizedDomain.Length - normalizedPattern.Length - 1] == '.';
    }

    public static bool IsDoHCanary(string rawDomain)
    {
        var domain = NormalizeDomain(rawDomain);
        foreach (var canary in DoHCanaryDomains)
        {
            if (DomainMatches(domain, canary, DomainMatchType.Wildcard))
                return true;
        }
        return false;
    }

    public static bool IsLoopbackIp(string? ip)
    {
        if (string.IsNullOrWhiteSpace(ip)) return false;
        return ip is "127.0.0.1" or "::1" or "localhost";
    }

    public static bool IsHardBlocked(PolicySnapshot snapshot, string rawDomain, DateTime utcNow, out PolicyRuleEntry? matchedRule)
    {
        var domain = NormalizeDomain(rawDomain);
        foreach (var rule in snapshot.GlobalHardBlocks)
        {
            if (IsRuleActive(rule, utcNow) && DomainMatches(domain, rule.NormalizedPattern, rule.MatchType))
            {
                matchedRule = rule;
                return true;
            }
        }
        matchedRule = null;
        return false;
    }

    public static PolicyDecision Evaluate(PolicySnapshot snapshot, string clientIp, string rawDomain, DateTime utcNow)
    {
        var domain = NormalizeDomain(rawDomain);
        snapshot.DevicesByIp.TryGetValue(clientIp, out var device);
        var deviceId = device?.Id;
        var ownerUserId = device?.OwnerUserId;

        // Tier 1: System Anti-Lockout (Loopback or Protected Domains)
        if (IsLoopbackIp(clientIp))
            return new PolicyDecision(RuleAction.Allow, "system_anti_lockout", null, deviceId, ownerUserId);

        foreach (var protectedDomain in snapshot.ProtectedDomains)
        {
            if (DomainMatches(domain, protectedDomain, DomainMatchType.Wildcard))
                return new PolicyDecision(RuleAction.Allow, "system_anti_lockout", null, deviceId, ownerUserId);
        }

        // Tier 2: Master Mode Override
        if (snapshot.MasterMode == MasterMode.Lockdown)
            return new PolicyDecision(RuleAction.Deny, "master_lockdown", null, deviceId, ownerUserId);

        if (snapshot.MasterMode == MasterMode.MonitorOnly)
            return new PolicyDecision(RuleAction.Allow, "master_monitor_only", null, deviceId, ownerUserId);

        // Tier 3: Admin Global Hard-Block
        foreach (var rule in snapshot.GlobalHardBlocks)
        {
            if (IsRuleActive(rule, utcNow) && DomainMatches(domain, rule.NormalizedPattern, rule.MatchType))
                return new PolicyDecision(RuleAction.Deny, "admin_hard_block", rule.Id, deviceId, ownerUserId);
        }

        // Tier 4: Admin Global Hard-Allow
        foreach (var rule in snapshot.GlobalHardAllows)
        {
            if (IsRuleActive(rule, utcNow) && DomainMatches(domain, rule.NormalizedPattern, rule.MatchType))
                return new PolicyDecision(RuleAction.Allow, "admin_hard_allow", rule.Id, deviceId, ownerUserId);
        }

        // Tier 5: Device Override Mode / Maintenance Bypass
        if (device is not null)
        {
            if (device.OverrideMode == DeviceOverrideMode.Blocked)
                return new PolicyDecision(RuleAction.Deny, "device_blocked", null, deviceId, ownerUserId);

            if (device.OverrideMode == DeviceOverrideMode.Unrestricted)
                return new PolicyDecision(RuleAction.Allow, "device_unrestricted", null, deviceId, ownerUserId);

            if (device.MaintenanceBypassUntilUtc.HasValue && device.MaintenanceBypassUntilUtc.Value > utcNow)
                return new PolicyDecision(RuleAction.Allow, "device_maintenance_bypass", null, deviceId, ownerUserId);
        }

        // Tier 6: Built-in DoH Canary Blocking (cannot be overridden by standard user rules)
        foreach (var canary in DoHCanaryDomains)
        {
            if (DomainMatches(domain, canary, DomainMatchType.Wildcard))
                return new PolicyDecision(RuleAction.Deny, "doh_canary_blocked", null, deviceId, ownerUserId);
        }

        // Tier 7: Per-Device & Per-User Rules (Deny strictly beats Allow within this tier)
        PolicyRuleEntry? matchedAllow = null;

        if (deviceId.HasValue && snapshot.DeviceRules.TryGetValue(deviceId.Value, out var dRules))
        {
            foreach (var rule in dRules)
            {
                if (!IsRuleActive(rule, utcNow) || !DomainMatches(domain, rule.NormalizedPattern, rule.MatchType))
                    continue;

                if (rule.Action == RuleAction.Deny)
                    return new PolicyDecision(RuleAction.Deny, "device_or_user_deny", rule.Id, deviceId, ownerUserId);

                matchedAllow ??= rule;
            }
        }

        if (ownerUserId.HasValue && snapshot.UserRules.TryGetValue(ownerUserId.Value, out var uRules))
        {
            foreach (var rule in uRules)
            {
                if (!IsRuleActive(rule, utcNow) || !DomainMatches(domain, rule.NormalizedPattern, rule.MatchType))
                    continue;

                if (rule.Action == RuleAction.Deny)
                    return new PolicyDecision(RuleAction.Deny, "device_or_user_deny", rule.Id, deviceId, ownerUserId);

                matchedAllow ??= rule;
            }
        }

        if (matchedAllow is not null)
            return new PolicyDecision(RuleAction.Allow, "device_or_user_allow", matchedAllow.Id, deviceId, ownerUserId);

        // Tier 8: Default Deny
        return new PolicyDecision(RuleAction.Deny, "default_deny", null, deviceId, ownerUserId);
    }

    private static bool IsRuleActive(PolicyRuleEntry rule, DateTime utcNow) =>
        rule.IsEnabled && (!rule.ExpiresAtUtc.HasValue || rule.ExpiresAtUtc.Value > utcNow);
}
