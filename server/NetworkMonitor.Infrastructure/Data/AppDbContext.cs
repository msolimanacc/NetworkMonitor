using Microsoft.EntityFrameworkCore;
using NetworkMonitor.Core.Domain;

namespace NetworkMonitor.Infrastructure.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<SetupKey> SetupKeys => Set<SetupKey>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<DeviceToken> DeviceTokens => Set<DeviceToken>();
    public DbSet<DnsRule> DnsRules => Set<DnsRule>();
    public DbSet<ApprovalRequest> ApprovalRequests => Set<ApprovalRequest>();
    public DbSet<DnsQueryLog> DnsQueryLogs => Set<DnsQueryLog>();
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<AppUser>(e =>
        {
            e.ToTable("users");
            e.HasKey(x => x.Id);
            e.Property(x => x.Username).HasMaxLength(64).IsRequired();
            e.Property(x => x.PasswordHash).IsRequired();
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(x => x.Username).IsUnique();
        });

        modelBuilder.Entity<RefreshToken>(e =>
        {
            e.ToTable("refresh_tokens");
            e.HasKey(x => x.Id);
            e.Property(x => x.TokenHash).HasMaxLength(128).IsRequired();
            e.Property(x => x.DeviceName).HasMaxLength(128);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasOne(x => x.User).WithMany(u => u.RefreshTokens).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SetupKey>(e =>
        {
            e.ToTable("setup_keys");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(128).IsRequired();
            e.Property(x => x.KeyHash).HasMaxLength(128).IsRequired();
            e.Property(x => x.KeyPrefix).HasMaxLength(24).IsRequired();
            e.Property(x => x.DefaultOverrideMode).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.AutoAssignPresetsCsv).HasMaxLength(512);
            e.HasIndex(x => x.KeyHash).IsUnique();
            e.HasOne(x => x.CreatedByUser).WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Device>(e =>
        {
            e.ToTable("devices");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(128).IsRequired();
            e.Property(x => x.Hostname).HasMaxLength(255);
            e.Property(x => x.LanIp).HasMaxLength(64);
            e.Property(x => x.NetBirdIp).HasMaxLength(64);
            e.Property(x => x.NetBirdPeerId).HasMaxLength(128);
            e.Property(x => x.OsType).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.OsVersion).HasMaxLength(128);
            e.Property(x => x.ClientKind).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.AgentVersion).HasMaxLength(64);
            e.Property(x => x.OverrideMode).HasConversion<string>().HasMaxLength(24);
            e.HasIndex(x => x.LanIp).IsUnique().HasFilter("\"LanIp\" IS NOT NULL");
            e.HasIndex(x => x.NetBirdIp).IsUnique().HasFilter("\"NetBirdIp\" IS NOT NULL");
            e.HasIndex(x => x.NetBirdPeerId);
            e.HasIndex(x => x.OwnerUserId);
            e.HasOne(x => x.OwnerUser).WithMany(u => u.Devices).HasForeignKey(x => x.OwnerUserId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.SetupKey).WithMany().HasForeignKey(x => x.SetupKeyId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<DeviceToken>(e =>
        {
            e.ToTable("device_tokens");
            e.HasKey(x => x.Id);
            e.Property(x => x.TokenHash).HasMaxLength(128).IsRequired();
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasOne(x => x.Device).WithMany(d => d.DeviceTokens).HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DnsRule>(e =>
        {
            e.ToTable("dns_rules");
            e.HasKey(x => x.Id);
            e.Property(x => x.Pattern).HasMaxLength(255).IsRequired();
            e.Property(x => x.MatchType).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Action).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Scope).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.PresetKey).HasMaxLength(64);
            e.Property(x => x.Note).HasMaxLength(255);
            e.HasIndex(x => new { x.Scope, x.IsEnabled, x.ExpiresAtUtc });
            e.HasOne(x => x.Device).WithMany(d => d.Rules).HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.CreatedByUser).WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ApprovalRequest>(e =>
        {
            e.ToTable("approval_requests");
            e.HasKey(x => x.Id);
            e.Property(x => x.Domain).HasMaxLength(255).IsRequired();
            e.Property(x => x.SuggestedMatchType).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.ReviewNote).HasMaxLength(255);
            e.HasIndex(x => new { x.Status, x.CreatedAtUtc });
            e.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.RequestedByUser).WithMany().HasForeignKey(x => x.RequestedByUserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.ReviewedByUser).WithMany().HasForeignKey(x => x.ReviewedByUserId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<DnsQueryLog>(e =>
        {
            e.ToTable("dns_query_logs");
            e.HasKey(x => x.Id);
            e.Property(x => x.ClientIp).HasMaxLength(64).IsRequired();
            e.Property(x => x.Domain).HasMaxLength(255).IsRequired();
            e.Property(x => x.QueryType).HasMaxLength(16).IsRequired();
            e.Property(x => x.ActionTaken).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Reason).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.TimestampUtc).IsDescending();
            e.HasIndex(x => new { x.DeviceId, x.TimestampUtc });
        });

        modelBuilder.Entity<SystemSetting>(e =>
        {
            e.ToTable("system_settings");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(64);
            e.Property(x => x.Value).IsRequired();
        });
    }
}
