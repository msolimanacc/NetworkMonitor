using NetworkMonitor.Core.Domain;
using NetworkMonitor.Core.Policy;
using Xunit;

namespace NetworkMonitor.Tests;

public sealed class PolicyEvaluatorTests
{
    private static readonly DateTime Now = new(2026, 12, 19, 18, 0, 0, DateTimeKind.Utc);
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid DeviceId = Guid.NewGuid();

    private static PolicySnapshot MakeSnapshot(
        MasterMode masterMode = MasterMode.Strict,
        string[]? protectedDomains = null,
        PolicyRuleEntry[]? hardBlocks = null,
        PolicyRuleEntry[]? hardAllows = null,
        PolicyRuleEntry[]? deviceRules = null,
        PolicyRuleEntry[]? userRules = null,
        DeviceOverrideMode overrideMode = DeviceOverrideMode.Inherit,
        DateTime? maintenanceBypassUntil = null)
    {
        var dev = new PolicyDeviceEntry(DeviceId, "192.0.2.50", "100.64.0.50", UserId, overrideMode, maintenanceBypassUntil);
        return new PolicySnapshot(
            masterMode,
            BlockedResponseMode.ZeroIp,
            5,
            ["https://1.1.1.1/dns-query"],
            ["1.1.1.1:53"],
            protectedDomains ?? [],
            hardBlocks ?? [],
            hardAllows ?? [],
            new Dictionary<Guid, IReadOnlyList<PolicyRuleEntry>> { [DeviceId] = deviceRules ?? [] },
            new Dictionary<Guid, IReadOnlyList<PolicyRuleEntry>> { [UserId] = userRules ?? [] },
            new Dictionary<string, PolicyDeviceEntry>(StringComparer.OrdinalIgnoreCase)
            {
                ["192.0.2.50"] = dev,
                ["100.64.0.50"] = dev
            });
    }

    [Fact]
    public void DefaultDeny_BlocksUnknownDomains()
    {
        var decision = PolicyEvaluator.Evaluate(MakeSnapshot(), "192.0.2.50", "random.example.com", Now);
        Assert.Equal(RuleAction.Deny, decision.Action);
        Assert.Equal("default_deny", decision.Reason);
    }

    [Fact]
    public void WildcardBoundary_DoesNotMatchPartialSuffix()
    {
        Assert.True(PolicyEvaluator.DomainMatches("example.com", "example.com", DomainMatchType.Wildcard));
        Assert.True(PolicyEvaluator.DomainMatches("a.b.example.com", "example.com", DomainMatchType.Wildcard));
        Assert.False(PolicyEvaluator.DomainMatches("notexample.com", "example.com", DomainMatchType.Wildcard));
        Assert.False(PolicyEvaluator.DomainMatches("sub.example.com", "example.com", DomainMatchType.Exact));
    }

    [Fact]
    public void SystemAntiLockout_OverridesLockdown()
    {
        var snap = MakeSnapshot(masterMode: MasterMode.Lockdown, protectedDomains: ["netbird.myhome.com"]);
        var loopback = PolicyEvaluator.Evaluate(snap, "127.0.0.1", "anything.com", Now);
        Assert.Equal(RuleAction.Allow, loopback.Action);
        Assert.Equal("system_anti_lockout", loopback.Reason);

        var nb = PolicyEvaluator.Evaluate(snap, "192.0.2.50", "api.netbird.myhome.com", Now);
        Assert.Equal(RuleAction.Allow, nb.Action);
        Assert.Equal("system_anti_lockout", nb.Reason);

        var other = PolicyEvaluator.Evaluate(snap, "192.0.2.50", "google.com", Now);
        Assert.Equal(RuleAction.Deny, other.Action);
        Assert.Equal("master_lockdown", other.Reason);
    }

    [Fact]
    public void HardBlock_BeatsHardAllow_Unrestricted_AndDeviceAllow()
    {
        var hb = new PolicyRuleEntry(Guid.NewGuid(), "tiktok.com", DomainMatchType.Wildcard, RuleAction.Deny, RuleScope.GlobalHardBlock, null, null, null, true);
        var ha = new PolicyRuleEntry(Guid.NewGuid(), "tiktok.com", DomainMatchType.Wildcard, RuleAction.Allow, RuleScope.GlobalHardAllow, null, null, null, true);
        var snap = MakeSnapshot(hardBlocks: [hb], hardAllows: [ha], overrideMode: DeviceOverrideMode.Unrestricted);

        var res = PolicyEvaluator.Evaluate(snap, "192.0.2.50", "www.tiktok.com", Now);
        Assert.Equal(RuleAction.Deny, res.Action);
        Assert.Equal("admin_hard_block", res.Reason);
    }

    [Fact]
    public void MaintenanceBypass_AllowsUntilExpiry()
    {
        var snapActive = MakeSnapshot(maintenanceBypassUntil: Now.AddMinutes(10));
        Assert.Equal("device_maintenance_bypass", PolicyEvaluator.Evaluate(snapActive, "192.0.2.50", "deb.debian.org", Now).Reason);

        var snapExpired = MakeSnapshot(maintenanceBypassUntil: Now.AddMinutes(-1));
        Assert.Equal("default_deny", PolicyEvaluator.Evaluate(snapExpired, "192.0.2.50", "deb.debian.org", Now).Reason);
    }

    [Fact]
    public void ExpiredTimedAllow_FallsBackToDefaultDeny()
    {
        var expired = new PolicyRuleEntry(Guid.NewGuid(), "example.com", DomainMatchType.Wildcard, RuleAction.Allow, RuleScope.Device, DeviceId, null, Now.AddSeconds(-5), true);
        var snap = MakeSnapshot(deviceRules: [expired]);

        var res = PolicyEvaluator.Evaluate(snap, "192.0.2.50", "example.com", Now);
        Assert.Equal(RuleAction.Deny, res.Action);
        Assert.Equal("default_deny", res.Reason);
    }

    [Fact]
    public void DeviceDeny_BeatsUserAllow()
    {
        var deviceDeny = new PolicyRuleEntry(Guid.NewGuid(), "youtube.com", DomainMatchType.Wildcard, RuleAction.Deny, RuleScope.Device, DeviceId, null, null, true);
        var userAllow = new PolicyRuleEntry(Guid.NewGuid(), "youtube.com", DomainMatchType.Wildcard, RuleAction.Allow, RuleScope.User, null, UserId, null, true);
        var snap = MakeSnapshot(deviceRules: [deviceDeny], userRules: [userAllow]);

        var res = PolicyEvaluator.Evaluate(snap, "192.0.2.50", "m.youtube.com", Now);
        Assert.Equal(RuleAction.Deny, res.Action);
        Assert.Equal("device_or_user_deny", res.Reason);
    }

    [Fact]
    public void DoHCanary_IsBlockedByDefault_AndBeatsUserAllow()
    {
        var userAllow = new PolicyRuleEntry(Guid.NewGuid(), "dns.google", DomainMatchType.Wildcard, RuleAction.Allow, RuleScope.User, null, UserId, null, true);
        var deviceAllow = new PolicyRuleEntry(Guid.NewGuid(), "cloudflare-dns.com", DomainMatchType.Wildcard, RuleAction.Allow, RuleScope.Device, DeviceId, null, null, true);
        var snap = MakeSnapshot(deviceRules: [deviceAllow], userRules: [userAllow]);

        Assert.Equal("doh_canary_blocked", PolicyEvaluator.Evaluate(snap, "192.0.2.50", "use-application-dns.net", Now).Reason);
        Assert.Equal("doh_canary_blocked", PolicyEvaluator.Evaluate(snap, "192.0.2.50", "dns.google", Now).Reason);
        Assert.Equal("doh_canary_blocked", PolicyEvaluator.Evaluate(snap, "192.0.2.50", "cloudflare-dns.com", Now).Reason);
    }

    [Fact]
    public void NormalizeDomain_StripsWildcardAndDots()
    {
        Assert.Equal("example.com", PolicyEvaluator.NormalizeDomain("  *.Example.COM.  "));
        Assert.Equal("sub.example.com", PolicyEvaluator.NormalizeDomain(".sub.example.com."));
    }

    [Fact]
    public void BuiltInServicePresets_IncludeHomeAndServerPresets()
    {
        Assert.NotNull(BuiltInServicePresets.Find("youtube"));
        Assert.NotNull(BuiltInServicePresets.Find("whatsapp"));
        Assert.NotNull(BuiltInServicePresets.Find("debian-ubuntu-apt"));
        Assert.NotNull(BuiltInServicePresets.Find("docker-hub"));
        Assert.NotNull(BuiltInServicePresets.Find("proxmox-updates"));
        Assert.NotNull(BuiltInServicePresets.Find("ntp-time"));
    }
}
