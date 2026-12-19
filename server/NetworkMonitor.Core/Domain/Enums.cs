namespace NetworkMonitor.Core.Domain;

public enum UserRole
{
    Admin = 0,
    User = 1
}

public enum MasterMode
{
    Strict = 0,
    MonitorOnly = 1,
    Lockdown = 2
}

public enum RuleAction
{
    Allow = 0,
    Deny = 1
}

public enum RuleScope
{
    GlobalHardBlock = 0,
    GlobalHardAllow = 1,
    User = 2,
    Device = 3
}

public enum DomainMatchType
{
    Wildcard = 0,
    Exact = 1
}

public enum DeviceOverrideMode
{
    Inherit = 0,
    Strict = 1,
    Unrestricted = 2,
    Blocked = 3
}

public enum ClientKind
{
    LanOnly = 0,
    DesktopAgent = 1,
    MobileApp = 2,
    ServerCli = 3
}

public enum OsType
{
    Unknown = 0,
    Windows = 1,
    MacOS = 2,
    Linux = 3,
    Android = 4,
    iOS = 5,
    IoT = 6
}

public enum ApprovalRequestStatus
{
    Pending = 0,
    Approved = 1,
    Denied = 2
}

public enum BlockedResponseMode
{
    ZeroIp = 0,
    NxDomain = 1
}
