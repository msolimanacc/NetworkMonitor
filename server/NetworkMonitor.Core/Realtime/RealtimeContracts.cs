namespace NetworkMonitor.Core.Realtime;

public sealed record RealtimeEvent(
    string Type,
    DateTime TimestampUtc,
    Guid? DeviceId,
    Guid? OwnerUserId,
    object Payload);

public interface IRealtimeEventBus
{
    Task PublishAsync(RealtimeEvent evt, CancellationToken cancellationToken = default);
    Task<bool> SendCommandToDeviceAsync(Guid deviceId, string commandType, object payload, CancellationToken cancellationToken = default);
    bool IsDeviceConnected(Guid deviceId);
}

public sealed class NullRealtimeEventBus : IRealtimeEventBus
{
    public static readonly NullRealtimeEventBus Instance = new();
    public Task PublishAsync(RealtimeEvent evt, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task<bool> SendCommandToDeviceAsync(Guid deviceId, string commandType, object payload, CancellationToken cancellationToken = default) => Task.FromResult(false);
    public bool IsDeviceConnected(Guid deviceId) => false;
}
