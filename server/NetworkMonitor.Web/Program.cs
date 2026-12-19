using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using NetworkMonitor.Core.Realtime;
using NetworkMonitor.Infrastructure.Auth;
using NetworkMonitor.Infrastructure.Data;
using NetworkMonitor.Infrastructure.Dns;
using NetworkMonitor.Infrastructure.Logging;
using NetworkMonitor.Infrastructure.NetBird;
using NetworkMonitor.Infrastructure.Policy;
using NetworkMonitor.Web.Realtime;

var builder = WebApplication.CreateBuilder(args);

// Database (PostgreSQL 17 via Npgsql)
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Host=127.0.0.1;Port=5432;Database=networkmonitor;Username=netmon;Password=netmon_dev_password";

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(connectionString));

// Core services
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient("DoH");
builder.Services.AddHttpClient("NetBird");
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

// Authentication: AdminCookie (MVC) + JWT Bearer (Client API)
var jwtService = new JwtTokenService(builder.Configuration);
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
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.SlidingExpiration = true;
        options.ExpireTimeSpan = TimeSpan.FromHours(12);
    })
    .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtService.GetIssuer(),
            ValidateAudience = true,
            ValidAudience = jwtService.GetAudience(),
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtService.GetSigningKey())),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30)
        };
    });

builder.Services.AddAuthorization();
builder.Services.AddControllersWithViews()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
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

app.UseStaticFiles();
app.UseRouting();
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

public partial class Program;
