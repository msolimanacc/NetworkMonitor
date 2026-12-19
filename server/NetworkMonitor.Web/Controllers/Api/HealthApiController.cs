using Microsoft.AspNetCore.Mvc;
using NetworkMonitor.Infrastructure.Dns;
using NetworkMonitor.Infrastructure.Policy;

namespace NetworkMonitor.Web.Controllers.Api;

[ApiController]
[Route("api/v1/health")]
public sealed class HealthApiController(
    IPolicyCache policyCache,
    DnsGatekeeperHostedService dnsService) : ControllerBase
{
    [HttpGet]
    public IActionResult Get()
    {
        var snapshot = policyCache.GetSnapshot();
        return Ok(new
        {
            status = "ok",
            masterMode = snapshot.MasterMode.ToString(),
            dnsEnabled = dnsService.IsEnabled,
            dnsPort = dnsService.BoundUdpPort == 0 ? 53 : dnsService.BoundUdpPort,
            serverTimeUtc = DateTime.UtcNow
        });
    }
}
