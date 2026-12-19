using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Infrastructure.Data;

namespace NetworkMonitor.Infrastructure.Logging;

public interface IBatchedQueryLogWriter
{
    void Enqueue(DnsQueryLog log);
}

public sealed class BatchedQueryLogWriter(
    IServiceScopeFactory scopeFactory,
    ILogger<BatchedQueryLogWriter> logger) : BackgroundService, IBatchedQueryLogWriter
{
    private readonly Channel<DnsQueryLog> _channel = Channel.CreateBounded<DnsQueryLog>(
        new BoundedChannelOptions(10_000)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

    private DateTime _lastPruneUtc = DateTime.MinValue;

    public void Enqueue(DnsQueryLog log) => _channel.Writer.TryWrite(log);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var batch = new List<DnsQueryLog>(200);
        using var flushTimer = new PeriodicTimer(TimeSpan.FromSeconds(2));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await flushTimer.WaitForNextTickAsync(stoppingToken);

                while (batch.Count < 200 && _channel.Reader.TryRead(out var item))
                    batch.Add(item);

                if (batch.Count > 0)
                {
                    await FlushAsync(batch, stoppingToken);
                    batch.Clear();
                }

                if (DateTime.UtcNow - _lastPruneUtc >= TimeSpan.FromHours(24))
                {
                    await PruneOldLogsAsync(stoppingToken);
                    _lastPruneUtc = DateTime.UtcNow;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error in BatchedQueryLogWriter.");
                batch.Clear();
            }
        }

        // Best-effort flush of remaining buffered logs on graceful shutdown
        try
        {
            _channel.Writer.TryComplete();
            using var flushCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            batch.Clear();
            while (batch.Count < 500 && _channel.Reader.TryRead(out var item))
                batch.Add(item);
            if (batch.Count > 0)
                await FlushAsync(batch, flushCts.Token);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Shutdown flush of DNS query logs failed.");
        }
    }

    private async Task FlushAsync(List<DnsQueryLog> batch, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.DnsQueryLogs.AddRange(batch);
        await db.SaveChangesAsync(ct);
    }

    private async Task PruneOldLogsAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (!db.Database.IsRelational()) return;

        var retentionSetting = await db.SystemSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == SettingKeys.LogRetentionDays, ct);

        int retentionDays = retentionSetting is not null && int.TryParse(retentionSetting.Value, out var days) && days > 0
            ? Math.Clamp(days, 1, 3650)
            : 30;

        var cutoff = DateTime.UtcNow.AddDays(-retentionDays);
        int deleted = await db.DnsQueryLogs.Where(l => l.TimestampUtc < cutoff).ExecuteDeleteAsync(ct);
        if (deleted > 0)
            logger.LogInformation("Pruned {Count} DNS query log rows older than {Days} days.", deleted, retentionDays);
    }
}
