using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Infrastructure.Auth;
using NetworkMonitor.Infrastructure.Data;
using NetworkMonitor.Infrastructure.Policy;
using Xunit;

namespace NetworkMonitor.Tests;

public sealed class NetworkMonitorWebFactory : WebApplicationFactory<Program>
{
    private readonly string _dbName = $"netmon_test_{Guid.NewGuid():N}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Dns:Enabled", "false");
        builder.UseSetting("Admin:Username", "admin");
        builder.UseSetting("Admin:Password", "AdminPass!123");
        builder.UseSetting("Jwt:SigningKey", "TEST_SIGNING_KEY_AT_LEAST_32_CHARS_LONG_2026!");
        builder.UseSetting("Auth:RequireHttpsCookie", "false");
        builder.UseSetting("RateLimit:AuthPermitsPerMinute", "1000");
        builder.UseSetting("AllowedHosts", "*");

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.RemoveAll<AppDbContext>();
            services.AddDbContext<AppDbContext>(options =>
                options.UseInMemoryDatabase(_dbName));
        });
    }
}

public sealed class ApiAndHierarchyIntegrationTests : IClassFixture<NetworkMonitorWebFactory>
{
    private readonly NetworkMonitorWebFactory _factory;

    public ApiAndHierarchyIntegrationTests(NetworkMonitorWebFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HealthEndpoint_ReturnsOk()
    {
        var client = _factory.CreateClient();
        var res = await client.GetAsync("/api/v1/health");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task AdminMvcDashboard_RedirectsUnauthenticatedUserToLogin()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var res = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Contains("/Account/Login", res.Headers.Location?.ToString());
    }

    [Fact]
    public async Task JwtLifecycle_Login_Refresh_Logout_Works()
    {
        var client = _factory.CreateClient();
        var loginRes = await client.PostAsJsonAsync("/api/v1/auth/login", new { username = "admin", password = "AdminPass!123", deviceName = "UnitTest" });
        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);

        var loginJson = await loginRes.Content.ReadFromJsonAsync<JsonElement>();
        string accessToken = loginJson.GetProperty("accessToken").GetString()!;
        string refreshToken = loginJson.GetProperty("refreshToken").GetString()!;
        Assert.False(string.IsNullOrEmpty(accessToken));

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var meRes = await client.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.OK, meRes.StatusCode);

        // Refresh rotates token
        var refRes = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken });
        Assert.Equal(HttpStatusCode.OK, refRes.StatusCode);
        var refJson = await refRes.Content.ReadFromJsonAsync<JsonElement>();
        string newRefresh = refJson.GetProperty("refreshToken").GetString()!;

        // Old refresh token is now revoked
        var oldRefRes = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, oldRefRes.StatusCode);

        // Logout revokes new refresh token
        var logoutRes = await client.PostAsJsonAsync("/api/v1/auth/logout", new { refreshToken = newRefresh });
        Assert.Equal(HttpStatusCode.NoContent, logoutRes.StatusCode);

        var afterLogout = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = newRefresh });
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);
    }

    [Fact]
    public async Task HierarchicalRules_RespectsHardBlock_And_RequestOnlyUsers()
    {
        Guid aliceId, bobId, aliceDeviceId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pw = scope.ServiceProvider.GetRequiredService<IPasswordService>();
            var cache = scope.ServiceProvider.GetRequiredService<IPolicyCache>();

            var alice = new AppUser { Username = "alice_" + Guid.NewGuid().ToString()[..6], Role = UserRole.User, CanSelfApprove = true, IsActive = true };
            alice.PasswordHash = pw.HashPassword(alice, "Pass!123");
            var bob = new AppUser { Username = "bob_" + Guid.NewGuid().ToString()[..6], Role = UserRole.User, CanSelfApprove = false, IsActive = true };
            bob.PasswordHash = pw.HashPassword(bob, "Pass!123");

            db.Users.AddRange(alice, bob);
            var aliceDev = new Device { Name = "Alice Phone", OwnerUserId = alice.Id, ClientKind = ClientKind.MobileApp };
            var bobDev = new Device { Name = "Bob Tablet", OwnerUserId = bob.Id, ClientKind = ClientKind.MobileApp };
            db.Devices.AddRange(aliceDev, bobDev);

            db.DnsRules.Add(new DnsRule
            {
                Pattern = "bad-site.example",
                MatchType = DomainMatchType.Wildcard,
                Action = RuleAction.Deny,
                Scope = RuleScope.GlobalHardBlock,
                IsEnabled = true
            });
            await db.SaveChangesAsync();
            await cache.ReloadAsync();

            aliceId = alice.Id;
            bobId = bob.Id;
            aliceDeviceId = aliceDev.Id;

            // Authenticate Alice (CanSelfApprove = true)
            var aliceClient = _factory.CreateClient();
            var aliceLogin = await (await aliceClient.PostAsJsonAsync("/api/v1/auth/login", new { username = alice.Username, password = "Pass!123" }))
                .Content.ReadFromJsonAsync<JsonElement>();
            aliceClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", aliceLogin.GetProperty("accessToken").GetString()!);

            // Alice CAN allow a normal domain directly (201)
            var okRule = await aliceClient.PostAsJsonAsync("/api/v1/rules", new { pattern = "docs.example.com", deviceId = aliceDeviceId });
            Assert.Equal(HttpStatusCode.Created, okRule.StatusCode);

            // Alice CANNOT override Admin GlobalHardBlock (403)
            var blocked = await aliceClient.PostAsJsonAsync("/api/v1/rules", new { pattern = "sub.bad-site.example", deviceId = aliceDeviceId });
            Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);

            // Authenticate Bob (CanSelfApprove = false)
            var bobClient = _factory.CreateClient();
            var bobLogin = await (await bobClient.PostAsJsonAsync("/api/v1/auth/login", new { username = bob.Username, password = "Pass!123" }))
                .Content.ReadFromJsonAsync<JsonElement>();
            bobClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bobLogin.GetProperty("accessToken").GetString()!);

            // Bob's Allow request becomes a Pending ApprovalRequest (202 Accepted)
            var reqRes = await bobClient.PostAsJsonAsync("/api/v1/rules", new { pattern = "game.example.com", deviceId = bobDev.Id });
            Assert.Equal(HttpStatusCode.Accepted, reqRes.StatusCode);
        }

        Assert.NotEqual(aliceId, bobId);
    }

    [Fact]
    public async Task CliSetupKey_OneOffEnrollment_Heartbeat_Policy_AndRevoke()
    {
        string rawKey;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var keySvc = scope.ServiceProvider.GetRequiredService<SetupKeyService>();
            var created = keySvc.CreateSetupKey("OneOff Server", false, 1, DateTime.UtcNow.AddDays(7), DeviceOverrideMode.Strict, ["debian-ubuntu-apt"], null);
            db.SetupKeys.Add(created.Entity);
            await db.SaveChangesAsync();
            rawKey = created.RawKey;
        }

        var client = _factory.CreateClient();

        // First enrollment succeeds with 201 and auto-applies debian-ubuntu-apt preset
        var enrollRes = await client.PostAsJsonAsync("/api/v1/cli/enroll", new
        {
            setupKey = rawKey,
            hostname = "server-nas-01",
            displayName = "Home NAS",
            lanIp = "192.0.2.70",
            osType = OsType.Linux,
            agentVersion = "0.1.0"
        });
        Assert.Equal(HttpStatusCode.Created, enrollRes.StatusCode);
        var json = await enrollRes.Content.ReadFromJsonAsync<JsonElement>();
        string deviceToken = json.GetProperty("deviceToken").GetString()!;
        Guid deviceId = json.GetProperty("deviceId").GetGuid();

        // Second enrollment with same one-off key MUST fail (401)
        var secondEnroll = await client.PostAsJsonAsync("/api/v1/cli/enroll", new { setupKey = rawKey, hostname = "second-srv" });
        Assert.Equal(HttpStatusCode.Unauthorized, secondEnroll.StatusCode);

        // Heartbeat & Policy succeed with valid device token
        client.DefaultRequestHeaders.Add("X-Device-Token", deviceToken);
        var hbRes = await client.PostAsJsonAsync("/api/v1/cli/heartbeat", new { lanIp = "192.0.2.70", agentVersion = "0.1.0", firewallActive = true, dnsLocked = true });
        Assert.Equal(HttpStatusCode.OK, hbRes.StatusCode);

        var polRes = await client.GetAsync("/api/v1/cli/policy");
        Assert.Equal(HttpStatusCode.OK, polRes.StatusCode);
        var polJson = await polRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(polJson.GetProperty("activeRules").GetArrayLength() >= 4);

        // Revoke device token -> subsequent calls MUST return 401
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tokens = await db.DeviceTokens.Where(t => t.DeviceId == deviceId).ToListAsync();
            foreach (var t in tokens) t.IsRevoked = true;
            await db.SaveChangesAsync();
        }

        var afterRevoke = await client.GetAsync("/api/v1/cli/policy");
        Assert.Equal(HttpStatusCode.Unauthorized, afterRevoke.StatusCode);
    }

    [Fact]
    public async Task WebSocket_IsolatesEventsPerUser_AndDeliversCliCommands()
    {
        string userAToken, userBToken, cliToken;
        Guid userADeviceId, cliDeviceId;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pw = scope.ServiceProvider.GetRequiredService<IPasswordService>();
            var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
            var keySvc = scope.ServiceProvider.GetRequiredService<SetupKeyService>();

            var userA = new AppUser { Username = "wsa_" + Guid.NewGuid().ToString()[..6], Role = UserRole.User, CanSelfApprove = true, IsActive = true };
            userA.PasswordHash = pw.HashPassword(userA, "Pass!123");
            var userB = new AppUser { Username = "wsb_" + Guid.NewGuid().ToString()[..6], Role = UserRole.User, CanSelfApprove = true, IsActive = true };
            userB.PasswordHash = pw.HashPassword(userB, "Pass!123");
            db.Users.AddRange(userA, userB);

            var devA = new Device { Name = "UserA Laptop", OwnerUserId = userA.Id, ClientKind = ClientKind.DesktopAgent };
            var devB = new Device { Name = "UserB Phone", OwnerUserId = userB.Id, ClientKind = ClientKind.MobileApp };
            db.Devices.AddRange(devA, devB);
            await db.SaveChangesAsync();

            userADeviceId = devA.Id;
            userAToken = (await jwt.IssueTokenPairAsync(userA, "ws-a", db)).AccessToken;
            userBToken = (await jwt.IssueTokenPairAsync(userB, "ws-b", db)).AccessToken;

            var sk = keySvc.CreateSetupKey("WS CLI", true, 5, null, DeviceOverrideMode.Strict, [], null);
            db.SetupKeys.Add(sk.Entity);
            await db.SaveChangesAsync();

            var (enroll, _) = await keySvc.EnrollAsync(db, sk.RawKey, "cli-ws-host", "WS Server", "192.0.2.88", null, OsType.Linux, null, "0.1.0");
            cliDeviceId = enroll!.Device.Id;
            cliToken = enroll.RawDeviceToken;
        }

        var wsClient = _factory.Server.CreateWebSocketClient();
        wsClient.ConfigureRequest = req => req.Headers.Authorization = $"Bearer {userAToken}";
        using var wsA = await wsClient.ConnectAsync(new Uri("ws://localhost/ws/events"), CancellationToken.None);

        var wsClientB = _factory.Server.CreateWebSocketClient();
        wsClientB.ConfigureRequest = req => req.Headers.Authorization = $"Bearer {userBToken}";
        using var wsB = await wsClientB.ConnectAsync(new Uri("ws://localhost/ws/events"), CancellationToken.None);

        var wsClientCli = _factory.Server.CreateWebSocketClient();
        wsClientCli.ConfigureRequest = req => req.Headers["X-Device-Token"] = cliToken;
        using var wsCli = await wsClientCli.ConnectAsync(new Uri("ws://localhost/ws/events"), CancellationToken.None);

        var bus = _factory.Services.GetRequiredService<NetworkMonitor.Core.Realtime.IRealtimeEventBus>();

        // Publish event owned by User A -> User A receives it, User B does NOT
        await bus.PublishAsync(new NetworkMonitor.Core.Realtime.RealtimeEvent(
            "dns.query", DateTime.UtcNow, userADeviceId, null, new { domain = "secret-a.example", actionTaken = "Deny" }));

        var bufA = new byte[4096];
        var resA = await wsA.ReceiveAsync(bufA, CancellationToken.None);
        var msgA = System.Text.Encoding.UTF8.GetString(bufA, 0, resA.Count);
        Assert.Contains("secret-a.example", msgA);

        // User B should NOT receive User A's event within 150ms
        using var timeoutB = new CancellationTokenSource(150);
        var bufB = new byte[4096];
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await wsB.ReceiveAsync(bufB, timeoutB.Token);
        });

        // Admin sends command.sync_policy to CLI server -> CLI receives it
        bool sent = await bus.SendCommandToDeviceAsync(cliDeviceId, "command.sync_policy", new { reason = "test" });
        Assert.True(sent);

        var bufCli = new byte[4096];
        using var timeoutCli = new CancellationTokenSource(2000);
        // Drain any initial device.updated? CLI does not receive device.updated, so first frame is command.sync_policy
        var resCli = await wsCli.ReceiveAsync(bufCli, timeoutCli.Token);
        var msgCli = System.Text.Encoding.UTF8.GetString(bufCli, 0, resCli.Count);
        Assert.Contains("command.sync_policy", msgCli);
    }
}
