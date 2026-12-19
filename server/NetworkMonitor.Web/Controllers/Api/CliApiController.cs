using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Core.Policy;
using NetworkMonitor.Core.Realtime;
using NetworkMonitor.Infrastructure.Auth;
using NetworkMonitor.Infrastructure.Data;
using NetworkMonitor.Infrastructure.Dns;
using NetworkMonitor.Infrastructure.Policy;

namespace NetworkMonitor.Web.Controllers.Api;

public sealed record CliEnrollRequest(
    string SetupKey,
    string Hostname,
    string? DisplayName = null,
    string? LanIp = null,
    string? NetBirdIp = null,
    OsType OsType = OsType.Linux,
    string? OsVersion = null,
    string? AgentVersion = null);

public sealed record CliHeartbeatRequest(
    string? LanIp,
    string? NetBirdIp,
    string? AgentVersion,
    bool FirewallActive,
    bool DnsLocked);

[ApiController]
[Route("api/v1/cli")]
public sealed class CliApiController(
    AppDbContext db,
    SetupKeyService setupKeyService,
    IPolicyCache policyCache,
    DnsGatekeeperHostedService dnsService,
    IRealtimeEventBus eventBus) : ControllerBase
{
    [HttpPost("enroll")]
    public async Task<IActionResult> Enroll([FromBody] CliEnrollRequest req, CancellationToken ct)
    {
        var (result, error) = await setupKeyService.EnrollAsync(
            db,
            req.SetupKey,
            req.Hostname,
            req.DisplayName,
            req.LanIp,
            req.NetBirdIp,
            req.OsType,
            req.OsVersion,
            req.AgentVersion,
            ct);

        if (result is null)
            return Unauthorized(new { error = error ?? "Enrollment failed." });

        await policyCache.ReloadAsync(ct);
        await eventBus.PublishAsync(new RealtimeEvent(
            "device.updated",
            DateTime.UtcNow,
            result.Device.Id,
            result.Device.OwnerUserId,
            new
            {
                deviceId = result.Device.Id,
                name = result.Device.Name,
                overrideMode = result.Device.OverrideMode.ToString(),
                online = true
            }), ct);

        return StatusCode(StatusCodes.Status201Created, new
        {
            deviceId = result.Device.Id,
            deviceToken = result.RawDeviceToken,
            name = result.Device.Name,
            overrideMode = result.Device.OverrideMode.ToString(),
            dnsServer = Request.Host.Host,
            dnsPort = dnsService.BoundUdpPort == 0 ? 53 : dnsService.BoundUdpPort,
            appliedPresets = result.AppliedPresets
        });
    }

    [HttpPost("heartbeat")]
    public async Task<IActionResult> Heartbeat([FromBody] CliHeartbeatRequest req, CancellationToken ct)
    {
        var deviceToken = await AuthenticateDeviceAsync(ct);
        if (deviceToken?.Device is null)
            return Unauthorized(new { error = "Invalid or revoked device token." });

        var device = deviceToken.Device;
        bool ipChanged = false;
        if (!string.IsNullOrWhiteSpace(req.LanIp) && req.LanIp.Trim() != device.LanIp)
        {
            device.LanIp = req.LanIp.Trim();
            ipChanged = true;
        }
        if (!string.IsNullOrWhiteSpace(req.NetBirdIp) && req.NetBirdIp.Trim() != device.NetBirdIp)
        {
            device.NetBirdIp = req.NetBirdIp.Trim();
            ipChanged = true;
        }

        device.AgentVersion = req.AgentVersion?.Trim() ?? device.AgentVersion;
        device.FirewallActive = req.FirewallActive;
        device.DnsLocked = req.DnsLocked;
        device.LastSeenUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);
        if (ipChanged)
            await policyCache.ReloadAsync(ct);

        return Ok(new { ok = true, serverTimeUtc = DateTime.UtcNow });
    }

    [HttpGet("policy")]
    public async Task<IActionResult> GetPolicy(CancellationToken ct)
    {
        var deviceToken = await AuthenticateDeviceAsync(ct);
        if (deviceToken?.Device is null)
            return Unauthorized(new { error = "Invalid or revoked device token." });

        var device = deviceToken.Device;
        var snapshot = policyCache.GetSnapshot();
        var now = DateTime.UtcNow;

        bool bypassActive = device.OverrideMode == DeviceOverrideMode.Unrestricted
            || (device.MaintenanceBypassUntilUtc.HasValue && device.MaintenanceBypassUntilUtc.Value > now)
            || snapshot.MasterMode == MasterMode.MonitorOnly;

        var activeRules = await db.DnsRules.AsNoTracking()
            .Where(r => r.IsEnabled
                && (!r.ExpiresAtUtc.HasValue || r.ExpiresAtUtc.Value > now)
                && (r.Scope == RuleScope.GlobalHardBlock
                    || r.Scope == RuleScope.GlobalHardAllow
                    || (r.Scope == RuleScope.Device && r.DeviceId == device.Id)
                    || (r.Scope == RuleScope.User && device.OwnerUserId.HasValue && r.UserId == device.OwnerUserId.Value)))
            .Select(r => new
            {
                r.Id,
                r.Pattern,
                matchType = r.MatchType.ToString(),
                action = r.Action.ToString(),
                scope = r.Scope.ToString(),
                r.ExpiresAtUtc
            })
            .ToListAsync(ct);

        return Ok(new
        {
            deviceId = device.Id,
            masterMode = snapshot.MasterMode.ToString(),
            overrideMode = device.OverrideMode.ToString(),
            maintenanceBypassUntilUtc = device.MaintenanceBypassUntilUtc,
            enforcementEnabled = !bypassActive,
            dnsPort = dnsService.BoundUdpPort == 0 ? 53 : dnsService.BoundUdpPort,
            protectedDomains = snapshot.ProtectedDomains,
            blockedDohHostnames = PolicyEvaluator.DoHCanaryDomains,
            activeRules
        });
    }

    private async Task<DeviceToken?> AuthenticateDeviceAsync(CancellationToken ct)
    {
        var rawToken = Request.Headers["X-Device-Token"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(rawToken)) return null;
        return await setupKeyService.ValidateDeviceTokenAsync(db, rawToken, ct);
    }
}
