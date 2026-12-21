using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Core.Realtime;
using NetworkMonitor.Infrastructure.Auth;
using NetworkMonitor.Infrastructure.Data;
using NetworkMonitor.Infrastructure.Dns;
using NetworkMonitor.Infrastructure.Logging;
using NetworkMonitor.Infrastructure.NetBird;
using NetworkMonitor.Infrastructure.Policy;
using NetworkMonitor.Web.Realtime;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

// Database (PostgreSQL 17 via Npgsql) — prefer safe builder over raw interpolated connection strings
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
{
    var pgHost = builder.Configuration["POSTGRES_HOST"] ?? "127.0.0.1";
    var pgPort = int.TryParse(builder.Configuration["POSTGRES_PORT"], out var p) ? p : 5432;
    var pgDb = builder.Configuration["POSTGRES_DB"] ?? "networkmonitor";
    var pgUser = builder.Configuration["POSTGRES_USER"] ?? "netmon";
    var pgPass = builder.Configuration["POSTGRES_PASSWORD"];

    if (string.IsNullOrWhiteSpace(pgPass))
    {
        if (builder.Environment.IsDevelopment())
            pgPass = "netmon_dev_password";
        else
            throw new InvalidOperationException("Database connection string or POSTGRES_PASSWORD must be configured.");
    }

    connectionString = new NpgsqlConnectionStringBuilder
    {
        Host = pgHost,
        Port = pgPort,
        Database = pgDb,
        Username = pgUser,
        Password = pgPass
    }.ConnectionString;
}

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(connectionString));

// Data protection for secrets at rest (e.g., NetBird API token) and cookies
var dataProtectionBuilder = builder.Services.AddDataProtection().SetApplicationName("NetworkMonitor");
var dpKeysPath = builder.Configuration["DataProtection:KeysPath"];
if (!string.IsNullOrWhiteSpace(dpKeysPath))
{
    var keysDir = Directory.CreateDirectory(dpKeysPath);
    dataProtectionBuilder.PersistKeysToFileSystem(keysDir);
}
builder.Services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();

// Core services
builder.Services.AddHttpClient("DoH").ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AllowAutoRedirect = false
});
builder.Services.AddHttpClient("NetBird").ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AllowAutoRedirect = false
});
builder.Services.AddSingleton<IPasswordService, PasswordService>();
builder.Services.AddSingleton<IJwtTokenService, JwtTokenService>();
builder.Services.AddSingleton<SetupKeyService>();

// Real-time WebSocket hub
builder.Services.AddSingleton<WebSocketHub>();
builder.Services.AddSingleton<IRealtimeEventBus>(sp => sp.GetRequiredService<WebSocketHub>());

// Policy cache, DNS resolver, batched logger, NetBird sync
builder.Services.AddSingleton<PolicyCacheService>();
builder.Services.AddSingleton<IPolicyCache>(sp => sp.GetRequiredService<PolicyCacheService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<PolicyCacheService>());

builder.Services.AddSingleton<IUpstreamDnsResolver, UpstreamDnsResolver>();

builder.Services.AddSingleton<BatchedQueryLogWriter>();
builder.Services.AddSingleton<IBatchedQueryLogWriter>(sp => sp.GetRequiredService<BatchedQueryLogWriter>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<BatchedQueryLogWriter>());

builder.Services.AddSingleton<DnsGatekeeperHostedService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<DnsGatekeeperHostedService>());

builder.Services.AddSingleton<NetBirdSyncHostedService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<NetBirdSyncHostedService>());

// Rate limiting on auth / enrollment endpoints
int authPermitsPerMinute = builder.Configuration.GetValue("RateLimit:AuthPermitsPerMinute", 20);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", httpContext =>
    {
        var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Math.Max(1, authPermitsPerMinute),
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });
    });
});

// Authentication: AdminCookie (MVC) + JWT Bearer (Client API)
var signingKey = JwtTokenService.ResolveSigningKey(builder.Configuration, builder.Environment.IsDevelopment());
var jwtIssuer = builder.Configuration["Jwt:Issuer"] ?? "NetworkMonitor";
var jwtAudience = builder.Configuration["Jwt:Audience"] ?? "NetworkMonitorClients";
bool requireHttpsCookie = builder.Configuration.GetValue("Auth:RequireHttpsCookie", !builder.Environment.IsDevelopment());

builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = "AdminCookie";
        options.DefaultChallengeScheme = "AdminCookie";
    })
    .AddCookie("AdminCookie", options =>
    {
        options.Cookie.Name = "NetMon.Admin";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = requireHttpsCookie ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.SlidingExpiration = true;
        options.ExpireTimeSpan = TimeSpan.FromHours(12);
        options.Events = new CookieAuthenticationEvents
        {
            OnValidatePrincipal = async ctx =>
            {
                var idStr = ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
                if (!Guid.TryParse(idStr, out var userId))
                {
                    ctx.RejectPrincipal();
                    await ctx.HttpContext.SignOutAsync("AdminCookie");
                    return;
                }

                var db = ctx.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                var user = await db.Users.AsNoTracking()
                    .Where(u => u.Id == userId)
                    .Select(u => new { u.IsActive, u.Role })
                    .FirstOrDefaultAsync();

                if (user is null || !user.IsActive || user.Role != UserRole.Admin)
                {
                    ctx.RejectPrincipal();
                    await ctx.HttpContext.SignOutAsync("AdminCookie");
                }
            }
        };
    })
    .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtIssuer,
            ValidateAudience = true,
            ValidAudience = jwtAudience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30)
        };
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = async ctx =>
            {
                var idStr = ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
                if (!Guid.TryParse(idStr, out var userId))
                {
                    ctx.Fail("Invalid user claim.");
                    return;
                }

                var db = ctx.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                var active = await db.Users.AsNoTracking()
                    .Where(u => u.Id == userId)
                    .Select(u => (bool?)u.IsActive)
                    .FirstOrDefaultAsync();

                if (active != true)
                    ctx.Fail("User account is inactive or no longer exists.");
            }
        };
    });

builder.Services.AddAuthorization();
builder.Services.AddControllersWithViews()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

// Restrict ForwardedHeaders strictly to loopback (Caddy) plus any explicitly configured trusted proxies/networks
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    var forwardLimit = builder.Configuration.GetValue("ReverseProxy:ForwardLimit", 1);
    options.ForwardLimit = Math.Max(1, forwardLimit);
    options.KnownProxies.Add(IPAddress.Loopback);
    options.KnownProxies.Add(IPAddress.IPv6Loopback);

    var extraProxies = builder.Configuration["ReverseProxy:KnownProxies"];
    if (!string.IsNullOrWhiteSpace(extraProxies))
    {
        foreach (var raw in extraProxies.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (IPAddress.TryParse(raw, out var proxyIp))
            {
                options.KnownProxies.Add(proxyIp);
                if (proxyIp.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    options.KnownProxies.Add(proxyIp.MapToIPv6());
            }
        }
    }

    var extraNetworks = builder.Configuration["ReverseProxy:KnownNetworks"];
    if (!string.IsNullOrWhiteSpace(extraNetworks))
    {
        foreach (var raw in extraNetworks.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (System.Net.IPNetwork.TryParse(raw, out var network))
                options.KnownIPNetworks.Add(network);
        }
    }
});

var app = builder.Build();

// Initialize DB & hot policy cache on startup
await DatabaseInitializer.InitializeAsync(app.Services);
await app.Services.GetRequiredService<IPolicyCache>().ReloadAsync();

app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Dashboard/Error");
}

// Baseline security headers with per-request CSP nonce for Admin Razor views
// (registered after UseExceptionHandler so error responses retain security headers).
app.Use(async (ctx, next) =>
{
    var nonce = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
    ctx.Items["CspNonce"] = nonce;

    ctx.Response.Headers.TryAdd("X-Content-Type-Options", "nosniff");
    ctx.Response.Headers.TryAdd("X-Frame-Options", "DENY");
    ctx.Response.Headers.TryAdd("Referrer-Policy", "strict-origin-when-cross-origin");
    ctx.Response.Headers.TryAdd("Permissions-Policy", "camera=(), microphone=(), geolocation=()");
    ctx.Response.Headers.TryAdd(
        "Content-Security-Policy",
        $"default-src 'self'; script-src 'self' 'nonce-{nonce}' https://cdn.jsdelivr.net; style-src 'self' 'unsafe-inline' https://cdn.jsdelivr.net; img-src 'self' data:; font-src 'self' https://cdn.jsdelivr.net; connect-src 'self' ws: wss:; frame-ancestors 'none'; base-uri 'self'; form-action 'self'");
    await next();
});

app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(30)
});

app.UseAuthentication();
app.UseAuthorization();

// Standard WebSocket endpoint
app.Map("/ws/events", async (HttpContext ctx, WebSocketHub hub) =>
{
    await hub.HandleAsync(ctx);
});

app.MapControllers();
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Dashboard}/{action=Index}/{id?}");

app.Run();

public sealed class DataProtectionSecretProtector(IDataProtectionProvider provider) : ISecretProtector
{
    private const string Prefix = "dp:v1:";
    private readonly IDataProtector _protector = provider.CreateProtector("NetworkMonitor.Secrets.v1");

    public string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return plaintext;
        if (plaintext.StartsWith(Prefix, StringComparison.Ordinal)) return plaintext;
        return Prefix + _protector.Protect(plaintext);
    }

    public string Unprotect(string stored)
    {
        if (string.IsNullOrEmpty(stored)) return stored;
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal)) return stored;
        return _protector.Unprotect(stored[Prefix.Length..]);
    }
}

public partial class Program;
