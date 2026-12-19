namespace NetworkMonitor.Core.Domain;

public class AppUser
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Username { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public UserRole Role { get; set; } = UserRole.User;
    public bool CanSelfApprove { get; set; } = true;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public ICollection<RefreshToken> RefreshTokens { get; set; } = [];
    public ICollection<Device> Devices { get; set; } = [];
}

public class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public AppUser? User { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public string? DeviceName { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? RevokedAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public bool IsActive(DateTime utcNow) => RevokedAtUtc is null && ExpiresAtUtc > utcNow;
}

public class SetupKey
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string KeyHash { get; set; } = string.Empty;
    public string KeyPrefix { get; set; } = string.Empty;
    public bool IsReusable { get; set; }
    public int? MaxUses { get; set; }
    public int UsedCount { get; set; }
    public DateTime? ExpiresAtUtc { get; set; }
    public bool IsRevoked { get; set; }
    public DeviceOverrideMode DefaultOverrideMode { get; set; } = DeviceOverrideMode.Strict;
    public string AutoAssignPresetsCsv { get; set; } = string.Empty;
    public Guid? CreatedByUserId { get; set; }
    public AppUser? CreatedByUser { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastUsedAtUtc { get; set; }

    public bool CanEnroll(DateTime utcNow)
    {
        if (IsRevoked) return false;
        if (ExpiresAtUtc.HasValue && ExpiresAtUtc.Value <= utcNow) return false;
        if (!IsReusable && UsedCount >= 1) return false;
        if (MaxUses.HasValue && UsedCount >= MaxUses.Value) return false;
        return true;
    }
}

public class Device
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string? Hostname { get; set; }
    public string? LanIp { get; set; }
    public string? NetBirdIp { get; set; }
    public string? NetBirdPeerId { get; set; }
    public OsType OsType { get; set; } = OsType.Unknown;
    public string? OsVersion { get; set; }
    public ClientKind ClientKind { get; set; } = ClientKind.LanOnly;
    public string? AgentVersion { get; set; }
    public bool FirewallActive { get; set; }
    public bool DnsLocked { get; set; }
    public Guid? OwnerUserId { get; set; }
    public AppUser? OwnerUser { get; set; }
    public Guid? SetupKeyId { get; set; }
    public SetupKey? SetupKey { get; set; }
    public DeviceOverrideMode OverrideMode { get; set; } = DeviceOverrideMode.Inherit;
    public DateTime? MaintenanceBypassUntilUtc { get; set; }
    public bool IsManagedAgent { get; set; }
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public ICollection<DeviceToken> DeviceTokens { get; set; } = [];
    public ICollection<DnsRule> Rules { get; set; } = [];
}

public class DeviceToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public bool IsRevoked { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? RevokedAtUtc { get; set; }
    public DateTime? LastUsedAtUtc { get; set; }
}

public class DnsRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Pattern { get; set; } = string.Empty;
    public DomainMatchType MatchType { get; set; } = DomainMatchType.Wildcard;
    public RuleAction Action { get; set; } = RuleAction.Allow;
    public RuleScope Scope { get; set; } = RuleScope.Device;
    public Guid? DeviceId { get; set; }
    public Device? Device { get; set; }
    public Guid? UserId { get; set; }
    public AppUser? User { get; set; }
    public string? PresetKey { get; set; }
    public DateTime? ExpiresAtUtc { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public AppUser? CreatedByUser { get; set; }
    public string? Note { get; set; }
    public bool IsEnabled { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public bool IsActiveAt(DateTime utcNow) => IsEnabled && (!ExpiresAtUtc.HasValue || ExpiresAtUtc.Value > utcNow);
}

public class ApprovalRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }
    public Guid RequestedByUserId { get; set; }
    public AppUser? RequestedByUser { get; set; }
    public string Domain { get; set; } = string.Empty;
    public DomainMatchType SuggestedMatchType { get; set; } = DomainMatchType.Wildcard;
    public int? SuggestedDurationMinutes { get; set; }
    public ApprovalRequestStatus Status { get; set; } = ApprovalRequestStatus.Pending;
    public Guid? ReviewedByUserId { get; set; }
    public AppUser? ReviewedByUser { get; set; }
    public string? ReviewNote { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ReviewedAtUtc { get; set; }
}

public class DnsQueryLog
{
    public long Id { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string ClientIp { get; set; } = string.Empty;
    public Guid? DeviceId { get; set; }
    public string Domain { get; set; } = string.Empty;
    public string QueryType { get; set; } = string.Empty;
    public RuleAction ActionTaken { get; set; }
    public string Reason { get; set; } = string.Empty;
    public Guid? MatchedRuleId { get; set; }
    public double LatencyMs { get; set; }
}

public class SystemSetting
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public static class SettingKeys
{
    public const string MasterMode = "MasterMode";
    public const string BlockedResponseMode = "BlockedResponseMode";
    public const string BlockedTtlSeconds = "BlockedTtlSeconds";
    public const string UpstreamDoHServers = "UpstreamDoHServers";
    public const string UpstreamUdpServers = "UpstreamUdpServers";
    public const string LogRetentionDays = "LogRetentionDays";
    public const string ProtectedDomains = "ProtectedDomains";
    public const string NetBirdApiUrl = "NetBirdApiUrl";
    public const string NetBirdApiToken = "NetBirdApiToken";
}
