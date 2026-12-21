using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetworkMonitor.Core.Dns;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Core.Policy;
using NetworkMonitor.Infrastructure.Auth;
using NetworkMonitor.Infrastructure.Data;
using NetworkMonitor.Infrastructure.Dns;
using NetworkMonitor.Infrastructure.Policy;
using Xunit;

namespace NetworkMonitor.Tests;

public sealed class SecurityRegressionTests : IClassFixture<NetworkMonitorWebFactory>
{
    private readonly NetworkMonitorWebFactory _factory;

    public SecurityRegressionTests(NetworkMonitorWebFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public void JwtSigningKey_ThrowsOutsideDevelopment_WhenMissingShortOrPlaceholder()
    {
        var missing = new ConfigurationBuilder().Build();
        Assert.Throws<InvalidOperationException>(() => JwtTokenService.ResolveSigningKey(missing, isDevelopment: false));

        var tooShort = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:SigningKey"] = "short"
        }).Build();
        Assert.Throws<InvalidOperationException>(() => JwtTokenService.ResolveSigningKey(tooShort, isDevelopment: false));

        var placeholder = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:SigningKey"] = JwtTokenService.DevFallbackSigningKey
        }).Build();
        Assert.Throws<InvalidOperationException>(() => JwtTokenService.ResolveSigningKey(placeholder, isDevelopment: false));

        var valid = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:SigningKey"] = "A_VERY_STRONG_UNIQUE_PRODUCTION_KEY_2026_123456!"
        }).Build();
        Assert.Equal("A_VERY_STRONG_UNIQUE_PRODUCTION_KEY_2026_123456!", JwtTokenService.ResolveSigningKey(valid, isDevelopment: false));
    }

    [Fact]
    public void IpValidation_RejectsReservedLoopbackAndMulticast()
    {
        Assert.True(IpValidation.TryNormalizeClientIp("192.0.2.50", out var v4, out _));
        Assert.Equal("192.0.2.50", v4);
        Assert.True(IpValidation.TryNormalizeClientIp("::ffff:192.0.2.51", out var mapped, out _));
        Assert.Equal("192.0.2.51", mapped);

        Assert.False(IpValidation.TryNormalizeClientIp("127.0.0.1", out _, out _));
        Assert.False(IpValidation.TryNormalizeClientIp("::1", out _, out _));
        Assert.False(IpValidation.TryNormalizeClientIp("0.0.0.0", out _, out _));
        Assert.False(IpValidation.TryNormalizeClientIp("224.0.0.1", out _, out _));
        Assert.False(IpValidation.TryNormalizeClientIp("not-an-ip", out _, out _));
    }

    [Fact]
    public async Task Devices_CannotHijackUnassignedServerCliOrCollideOnIp()
    {
        string userAToken, userBToken;
        Guid userBDeviceId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pw = scope.ServiceProvider.GetRequiredService<IPasswordService>();
            var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
            var keySvc = scope.ServiceProvider.GetRequiredService<SetupKeyService>();

            var userA = new AppUser { Username = "sec_a_" + Guid.NewGuid().ToString()[..6], Role = UserRole.User, CanSelfApprove = true, IsActive = true };
            userA.PasswordHash = pw.HashPassword(userA, "StrongPass!123");
            var userB = new AppUser { Username = "sec_b_" + Guid.NewGuid().ToString()[..6], Role = UserRole.User, CanSelfApprove = true, IsActive = true };
            userB.PasswordHash = pw.HashPassword(userB, "StrongPass!123");
            db.Users.AddRange(userA, userB);

            var devB = new Device { Name = "UserB Dev", OwnerUserId = userB.Id, LanIp = "10.10.2.20", ClientKind = ClientKind.DesktopAgent };
            var unassigned = new Device { Name = "Unassigned LAN", OwnerUserId = null, LanIp = "10.10.2.30", ClientKind = ClientKind.LanOnly };
            db.Devices.AddRange(devB, unassigned);

            var sk = keySvc.CreateSetupKey("Sec CLI", true, 5, null, DeviceOverrideMode.Strict, [], null);
            db.SetupKeys.Add(sk.Entity);
            await db.SaveChangesAsync();

            var (enroll, _) = await keySvc.EnrollAsync(db, sk.RawKey, "prod-nas", "Prod NAS", "10.10.2.10", null, OsType.Linux, null, "0.1.0");
            Assert.NotNull(enroll);

            userBDeviceId = devB.Id;
            userAToken = (await jwt.IssueTokenPairAsync(userA, "a", db)).AccessToken;
            userBToken = (await jwt.IssueTokenPairAsync(userB, "b", db)).AccessToken;
        }

        var clientA = _factory.CreateClient();
        clientA.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", userAToken);

        // Cannot claim ServerCli server IP
        var hijackCli = await clientA.PostAsJsonAsync("/api/v1/devices/register", new
        {
            name = "Fake", lanIp = "10.10.2.10", osType = OsType.Linux, clientKind = ClientKind.DesktopAgent
        });
        Assert.Equal(HttpStatusCode.Conflict, hijackCli.StatusCode);

        // Cannot claim unassigned LAN device IP
        var hijackUnassigned = await clientA.PostAsJsonAsync("/api/v1/devices/register", new
        {
            name = "Fake2", lanIp = "10.10.2.30", osType = OsType.Linux, clientKind = ClientKind.DesktopAgent
        });
        Assert.Equal(HttpStatusCode.Conflict, hijackUnassigned.StatusCode);

        // Cannot collide with another user's IP via register or heartbeat
        var collideReg = await clientA.PostAsJsonAsync("/api/v1/devices/register", new
        {
            name = "Collide", lanIp = "10.10.2.20", osType = OsType.Linux, clientKind = ClientKind.DesktopAgent
        });
        Assert.Equal(HttpStatusCode.Conflict, collideReg.StatusCode);

        var ownReg = await clientA.PostAsJsonAsync("/api/v1/devices/register", new
        {
            name = "Legit A", lanIp = "10.10.2.99", osType = OsType.Linux, clientKind = ClientKind.DesktopAgent
        });
        Assert.Equal(HttpStatusCode.OK, ownReg.StatusCode);
        var ownId = (await ownReg.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var collideHb = await clientA.PostAsJsonAsync($"/api/v1/devices/{ownId}/heartbeat", new
        {
            lanIp = "10.10.2.20", firewallActive = true, dnsLocked = true
        });
        Assert.Equal(HttpStatusCode.Conflict, collideHb.StatusCode);

        // Reject invalid/loopback IP
        var badHb = await clientA.PostAsJsonAsync($"/api/v1/devices/{ownId}/heartbeat", new
        {
            lanIp = "127.0.0.1", firewallActive = true, dnsLocked = true
        });
        Assert.Equal(HttpStatusCode.BadRequest, badHb.StatusCode);
        Assert.NotEqual(ownId, userBDeviceId);
        Assert.False(string.IsNullOrEmpty(userBToken));
    }

    [Fact]
    public async Task Rules_CannotDeleteAdminDenyRule_CannotAllowDoHCanary_AndRequestOnlyCannotDisablePresets()
    {
        string userToken, reqOnlyToken;
        Guid adminDenyRuleId, userDeviceId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pw = scope.ServiceProvider.GetRequiredService<IPasswordService>();
            var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();

            var admin = await db.Users.FirstAsync(u => u.Role == UserRole.Admin);
            var user = new AppUser { Username = "ru_" + Guid.NewGuid().ToString()[..6], Role = UserRole.User, CanSelfApprove = true, IsActive = true };
            user.PasswordHash = pw.HashPassword(user, "StrongPass!123");
            var reqOnly = new AppUser { Username = "ro_" + Guid.NewGuid().ToString()[..6], Role = UserRole.User, CanSelfApprove = false, IsActive = true };
            reqOnly.PasswordHash = pw.HashPassword(reqOnly, "StrongPass!123");
            db.Users.AddRange(user, reqOnly);

            var dev = new Device { Name = "User Dev", OwnerUserId = user.Id, ClientKind = ClientKind.MobileApp };
            var roDev = new Device { Name = "RO Dev", OwnerUserId = reqOnly.Id, ClientKind = ClientKind.MobileApp };
            db.Devices.AddRange(dev, roDev);

            var adminDeny = new DnsRule
            {
                Pattern = "blocked-by-admin.example",
                MatchType = DomainMatchType.Wildcard,
                Action = RuleAction.Deny,
                Scope = RuleScope.User,
                UserId = user.Id,
                CreatedByUserId = admin.Id,
                IsEnabled = true
            };
            db.DnsRules.Add(adminDeny);
            await db.SaveChangesAsync();

            adminDenyRuleId = adminDeny.Id;
            userDeviceId = dev.Id;
            userToken = (await jwt.IssueTokenPairAsync(user, "u", db)).AccessToken;
            reqOnlyToken = (await jwt.IssueTokenPairAsync(reqOnly, "ro", db)).AccessToken;
        }

        var userClient = _factory.CreateClient();
        userClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", userToken);

        // Cannot delete Admin-created User-scoped Deny rule
        var delAdminRule = await userClient.DeleteAsync($"/api/v1/rules/{adminDenyRuleId}");
        Assert.Equal(HttpStatusCode.Forbidden, delAdminRule.StatusCode);

        // ListRules reports canDelete=false for Admin-created rule
        var list = await (await userClient.GetAsync("/api/v1/rules")).Content.ReadFromJsonAsync<JsonElement>();
        var target = list.EnumerateArray().First(x => x.GetProperty("id").GetGuid() == adminDenyRuleId);
        Assert.False(target.GetProperty("canDelete").GetBoolean());

        // Cannot allow DoH canary domain
        var dohRule = await userClient.PostAsJsonAsync("/api/v1/rules", new { pattern = "dns.google", deviceId = userDeviceId });
        Assert.Equal(HttpStatusCode.Forbidden, dohRule.StatusCode);

        // Request-Only user cannot disable presets
        var roClient = _factory.CreateClient();
        roClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", reqOnlyToken);
        var disablePreset = await roClient.PostAsJsonAsync("/api/v1/presets/youtube/toggle", new { enabled = false, scope = RuleScope.User });
        Assert.Equal(HttpStatusCode.Forbidden, disablePreset.StatusCode);
    }

    [Fact]
    public async Task DeactivatedUser_JwtIsRejectedImmediately()
    {
        string token;
        Guid userId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pw = scope.ServiceProvider.GetRequiredService<IPasswordService>();
            var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();

            var u = new AppUser { Username = "deact_" + Guid.NewGuid().ToString()[..6], Role = UserRole.User, CanSelfApprove = true, IsActive = true };
            u.PasswordHash = pw.HashPassword(u, "StrongPass!123");
            db.Users.Add(u);
            await db.SaveChangesAsync();

            userId = u.Id;
            token = (await jwt.IssueTokenPairAsync(u, "d", db)).AccessToken;
        }

        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var u = await db.Users.FindAsync(userId);
            u!.IsActive = false;
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task ConcurrentOneOffSetupKeyAndRefreshToken_OnlyOneSucceeds()
    {
        string rawKey, refreshToken;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var keySvc = scope.ServiceProvider.GetRequiredService<SetupKeyService>();
            var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
            var admin = await db.Users.FirstAsync(u => u.Role == UserRole.Admin);

            var sk = keySvc.CreateSetupKey("Race OneOff", false, 1, DateTime.UtcNow.AddDays(1), DeviceOverrideMode.Strict, [], admin.Id);
            db.SetupKeys.Add(sk.Entity);
            await db.SaveChangesAsync();
            rawKey = sk.RawKey;

            refreshToken = (await jwt.IssueTokenPairAsync(admin, "race-rt", db)).RefreshToken;
        }

        var client = _factory.CreateClient();
        var enrollTasks = Enumerable.Range(0, 5).Select(i =>
            client.PostAsJsonAsync("/api/v1/cli/enroll", new { setupKey = rawKey, hostname = $"race-host-{i}" }));
        var enrollResults = await Task.WhenAll(enrollTasks);
        Assert.Equal(1, enrollResults.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(4, enrollResults.Count(r => r.StatusCode == HttpStatusCode.Unauthorized));

        var refreshTasks = Enumerable.Range(0, 5).Select(_ =>
            client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken }));
        var refreshResults = await Task.WhenAll(refreshTasks);
        Assert.Equal(1, refreshResults.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(4, refreshResults.Count(r => r.StatusCode == HttpStatusCode.Unauthorized));
    }

    [Fact]
    public void UpstreamDnsResolver_ValidatesUdpResponsesAndCacheability()
    {
        var queryPkt = DnsPacketCodecTests.BuildQueryPacket(0x1111, "example.com", 1);
        Assert.True(DnsPacketCodec.TryParseQuery(queryPkt, out var q));

        var validResp = DnsPacketCodec.BuildBlockedResponse(queryPkt, q, BlockedResponseMode.ZeroIp, 10);
        Assert.True(UpstreamDnsResolver.IsCacheableResponse(validResp));

        // SERVFAIL and TC=1 must NOT be cached
        var servFail = DnsPacketCodec.BuildServFailResponse(queryPkt);
        Assert.False(UpstreamDnsResolver.IsCacheableResponse(servFail));

        var truncated = (byte[])validResp.Clone();
        truncated[2] |= 0x02; // TC bit
        Assert.False(UpstreamDnsResolver.IsCacheableResponse(truncated));

        var expectedEp = new IPEndPoint(IPAddress.Parse("1.1.1.1"), 53);
        var spoofedEp = new IPEndPoint(IPAddress.Parse("9.9.9.9"), 53);

        Assert.True(UpstreamDnsResolver.IsValidUdpResponse(validResp, expectedEp, expectedEp, 0x1111, q));
        Assert.False(UpstreamDnsResolver.IsValidUdpResponse(validResp, spoofedEp, expectedEp, 0x1111, q));
        Assert.False(UpstreamDnsResolver.IsValidUdpResponse(validResp, expectedEp, expectedEp, 0x2222, q));

        // Query packet (QR=0) rejected as UDP response
        Assert.False(UpstreamDnsResolver.IsValidUdpResponse(queryPkt, expectedEp, expectedEp, 0x1111, q));

        // Different question domain rejected
        var wrongQ = DnsPacketCodecTests.BuildQueryPacket(0x1111, "evil.com", 1);
        Assert.True(DnsPacketCodec.TryParseQuery(wrongQ, out var wq));
        var wrongResp = DnsPacketCodec.BuildBlockedResponse(wrongQ, wq, BlockedResponseMode.ZeroIp, 10);
        Assert.False(UpstreamDnsResolver.IsValidUdpResponse(wrongResp, expectedEp, expectedEp, 0x1111, q));
    }

    [Fact]
    public async Task WebSocket_RejectsQueryStringTokenByDefault()
    {
        string token;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
            var admin = await db.Users.FirstAsync(u => u.Role == UserRole.Admin);
            token = (await jwt.IssueTokenPairAsync(admin, "ws-q", db)).AccessToken;
        }

        var wsClient = _factory.Server.CreateWebSocketClient();
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await wsClient.ConnectAsync(new Uri($"ws://localhost/ws/events?access_token={token}"), CancellationToken.None);
        });
    }

    [Fact]
    public async Task SecurityHeaders_IncludeNonceCspAndXFrameOptions()
    {
        var client = _factory.CreateClient();
        var resp = await client.GetAsync("/api/v1/health");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True(resp.Headers.TryGetValues("Content-Security-Policy", out var cspValues));
        var csp = cspValues.Single();
        Assert.Contains("default-src 'self'", csp);
        Assert.Contains("'nonce-", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.Equal("DENY", resp.Headers.GetValues("X-Frame-Options").Single());
    }

    [Fact]
    public async Task CreateRule_RequestOnlyUserDeny_ReturnsCanDeleteFalse()
    {
        string userToken;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
            var pwd = scope.ServiceProvider.GetRequiredService<IPasswordService>();
            var u = new AppUser
            {
                Username = $"reqonly-{Guid.NewGuid():N}",
                Role = UserRole.User,
                CanSelfApprove = false,
                IsActive = true
            };
            u.PasswordHash = pwd.HashPassword(u, "StrongPassword!123");
            db.Users.Add(u);
            await db.SaveChangesAsync();
            userToken = (await jwt.IssueTokenPairAsync(u, "ro-dev", db)).AccessToken;
        }

        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", userToken);
        var resp = await client.PostAsJsonAsync("/api/v1/rules", new
        {
            pattern = $"deny-{Guid.NewGuid():N}.example.com",
            matchType = "Exact",
            action = "Deny",
            scope = "User"
        });
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        var body = await resp.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.False(body.GetProperty("canDelete").GetBoolean());
    }

    [Fact]
    public void IpValidation_RejectsReservedRangesAndChecksStrictCgnat()
    {
        Assert.False(IpValidation.TryNormalizeClientIp("0.1.2.3", out _, out _));
        Assert.False(IpValidation.TryNormalizeClientIp("240.0.0.1", out _, out _));
        Assert.True(IpValidation.TryNormalizeClientIp("100.64.0.10", out var norm, out _));
        Assert.Equal("100.64.0.10", norm);
        Assert.True(IpValidation.IsNetBirdCgnatIp(IPAddress.Parse("100.64.0.10")));
        Assert.False(IpValidation.IsNetBirdCgnatIp(IPAddress.Parse("100.1.2.3")));
    }

    [Fact]
    public async Task WebSocket_CookieAuth_RejectsMissingOrMismatchedOrigin()
    {
        var client = _factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var loginPage = await client.GetStringAsync("/Account/Login");
        var marker = "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"";
        int start = loginPage.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0);
        start += marker.Length;
        int end = loginPage.IndexOf('"', start);
        var antiForgery = loginPage[start..end];

        var loginResp = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = antiForgery,
            ["Username"] = "admin",
            ["Password"] = "AdminPass!123"
        }));
        Assert.Equal(HttpStatusCode.Redirect, loginResp.StatusCode);
        var cookie = loginResp.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("NetMon.Admin=", StringComparison.Ordinal)).Split(';')[0];

        // Same-origin cookie WS upgrade MUST succeed
        var wsOk = _factory.Server.CreateWebSocketClient();
        wsOk.ConfigureRequest = req =>
        {
            req.Headers.Cookie = cookie;
            req.Headers.Origin = "http://localhost";
        };
        using var okSocket = await wsOk.ConnectAsync(new Uri("ws://localhost/ws/events"), CancellationToken.None);
        Assert.Equal(System.Net.WebSockets.WebSocketState.Open, okSocket.State);
        await okSocket.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);

        // Missing Origin MUST be rejected
        var wsMissing = _factory.Server.CreateWebSocketClient();
        wsMissing.ConfigureRequest = req => req.Headers.Cookie = cookie;
        await Assert.ThrowsAnyAsync<Exception>(() =>
            wsMissing.ConnectAsync(new Uri("ws://localhost/ws/events"), CancellationToken.None));

        // Scheme mismatch (https:// Origin against http:// request) MUST be rejected
        var wsScheme = _factory.Server.CreateWebSocketClient();
        wsScheme.ConfigureRequest = req =>
        {
            req.Headers.Cookie = cookie;
            req.Headers.Origin = "https://localhost";
        };
        await Assert.ThrowsAnyAsync<Exception>(() =>
            wsScheme.ConnectAsync(new Uri("ws://localhost/ws/events"), CancellationToken.None));

        // Wrong port MUST be rejected
        var wsPort = _factory.Server.CreateWebSocketClient();
        wsPort.ConfigureRequest = req =>
        {
            req.Headers.Cookie = cookie;
            req.Headers.Origin = "http://localhost:9999";
        };
        await Assert.ThrowsAnyAsync<Exception>(() =>
            wsPort.ConnectAsync(new Uri("ws://localhost/ws/events"), CancellationToken.None));
    }

    [Fact]
    public async Task ReverseProxy_TrustedProxyAndNetwork_AppliesForwardedHeaders_AndRejectsUntrusted()
    {
        using var factory = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("AllowedHosts", "localhost;127.0.0.1;192.0.2.5;netmon.example.com");
            builder.UseSetting("ReverseProxy:KnownProxies", "192.0.2.2");
            builder.UseSetting("ReverseProxy:KnownNetworks", "192.0.2.0/24");
            builder.UseSetting("Server:PublicUrl", "https://netmon.example.com");
        });

        // Trusted exact IP (KnownProxies)
        var exactCtx = await factory.Server.SendAsync(ctx =>
        {
            ctx.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.2");
            ctx.Request.Scheme = "http";
            ctx.Request.Host = new HostString("netmon.example.com");
            ctx.Request.Path = "/api/v1/health";
            ctx.Request.Headers["X-Forwarded-Proto"] = "https";
            ctx.Request.Headers["X-Forwarded-For"] = "203.0.113.10";
        });
        Assert.Equal(StatusCodes.Status200OK, exactCtx.Response.StatusCode);
        Assert.Equal("https", exactCtx.Request.Scheme);
        Assert.Equal("203.0.113.10", exactCtx.Connection.RemoteIpAddress?.ToString());

        // Trusted subnet (KnownNetworks)
        var netCtx = await factory.Server.SendAsync(ctx =>
        {
            ctx.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.25");
            ctx.Request.Scheme = "http";
            ctx.Request.Host = new HostString("netmon.example.com");
            ctx.Request.Path = "/api/v1/health";
            ctx.Request.Headers["X-Forwarded-Proto"] = "https";
            ctx.Request.Headers["X-Forwarded-For"] = "203.0.113.10";
        });
        Assert.Equal(StatusCodes.Status200OK, netCtx.Response.StatusCode);
        Assert.Equal("https", netCtx.Request.Scheme);
        Assert.Equal("203.0.113.10", netCtx.Connection.RemoteIpAddress?.ToString());

        // Untrusted source IP must NOT apply forwarded headers
        var untrustedCtx = await factory.Server.SendAsync(ctx =>
        {
            ctx.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.7");
            ctx.Request.Scheme = "http";
            ctx.Request.Host = new HostString("netmon.example.com");
            ctx.Request.Path = "/api/v1/health";
            ctx.Request.Headers["X-Forwarded-Proto"] = "https";
            ctx.Request.Headers["X-Forwarded-For"] = "203.0.113.10";
        });
        Assert.Equal(StatusCodes.Status200OK, untrustedCtx.Response.StatusCode);
        Assert.Equal("http", untrustedCtx.Request.Scheme);
        Assert.Equal("198.51.100.7", untrustedCtx.Connection.RemoteIpAddress?.ToString());

        // Unlisted Host header MUST be rejected by HostFilteringMiddleware
        var badHostCtx = await factory.Server.SendAsync(ctx =>
        {
            ctx.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.2");
            ctx.Request.Scheme = "http";
            ctx.Request.Host = new HostString("evil.example.com");
            ctx.Request.Path = "/api/v1/health";
        });
        Assert.Equal(StatusCodes.Status400BadRequest, badHostCtx.Response.StatusCode);
    }

    [Fact]
    public async Task PolicyCache_AutoProtectsServerPublicUrlDomain()
    {
        using var factory = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Server:PublicUrl", "https://netmon.example.com");
        });

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var setting = await db.SystemSettings.FindAsync(SettingKeys.ProtectedDomains);
        if (setting is null)
        {
            db.SystemSettings.Add(new SystemSetting { Key = SettingKeys.ProtectedDomains, Value = string.Empty });
        }
        else
        {
            setting.Value = string.Empty;
        }
        await db.SaveChangesAsync();

        var cache = scope.ServiceProvider.GetRequiredService<IPolicyCache>();
        await cache.ReloadAsync();
        var snap = cache.GetSnapshot();

        Assert.Contains("netmon.example.com", snap.ProtectedDomains, StringComparer.OrdinalIgnoreCase);
        var decision = PolicyEvaluator.Evaluate(snap, "192.0.2.50", "netmon.example.com", DateTime.UtcNow);
        Assert.Equal(RuleAction.Allow, decision.Action);
        Assert.Equal("system_anti_lockout", decision.Reason);
    }
}
