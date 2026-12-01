namespace OpenGCC.Bus;

public enum EcuNodeState
{
    Offline,
    Starting,
    Online,
    Faulted
}

public sealed record EcuNodeInfo(
    string NodeId,
    string DisplayName,
    string Category,
    EcuNodeState State,
    DateTimeOffset LastHeartbeat,
    string StatusMessage = "");

/// <summary>
/// 挂载在 OpenGCC 总线上的独立模块（ECU 节点）契约。
/// </summary>
public interface IBusNode : IAsyncDisposable
{
    string NodeId { get; }
    string DisplayName { get; }
    string Category { get; }
    EcuNodeState State { get; }
    string StatusMessage { get; }

    Task StartAsync(IMessageBus bus, CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// ECU 节点便捷基类，自动管理总线引用、订阅释放与心跳上报。
/// </summary>
public abstract class BusNodeBase : IBusNode
{
    private readonly List<IDisposable> _subscriptions = [];
    private CancellationTokenSource? _nodeCts;
    private Task? _heartbeatTask;

    protected IMessageBus? Bus { get; private set; }

    public abstract string NodeId { get; }
    public abstract string DisplayName { get; }
    public abstract string Category { get; }
    public EcuNodeState State { get; protected set; } = EcuNodeState.Offline;
    public string StatusMessage { get; protected set; } = "未启动";

    public async Task StartAsync(IMessageBus bus, CancellationToken cancellationToken = default)
    {
        Bus = bus;
        State = EcuNodeState.Starting;
        StatusMessage = "正在初始化...";
        _nodeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        try
        {
            await OnStartAsync(_nodeCts.Token);
            State = EcuNodeState.Online;
            if (StatusMessage == "正在初始化...")
            {
                StatusMessage = "运行正常";
            }

            Publish(BusArbitrationId.NodeStatusChanged, new Payloads.NodeStatusPayload(NodeId, DisplayName, State, StatusMessage), BusPriority.Low, $"{DisplayName} 上线");
            _heartbeatTask = RunHeartbeatLoopAsync(_nodeCts.Token);
        }
        catch (Exception ex)
        {
            State = EcuNodeState.Faulted;
            StatusMessage = $"启动异常: {ex.Message}";
            Publish(BusArbitrationId.SafetyFaultAlert, new Payloads.NodeStatusPayload(NodeId, DisplayName, State, StatusMessage), BusPriority.Critical, $"{DisplayName} 启动失败");
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_nodeCts is not null)
        {
            await _nodeCts.CancelAsync();
        }

        if (_heartbeatTask is not null)
        {
            try { await _heartbeatTask; } catch (OperationCanceledException) { }
        }

        foreach (var sub in _subscriptions)
        {
            sub.Dispose();
        }
        _subscriptions.Clear();

        await OnStopAsync(cancellationToken);
        State = EcuNodeState.Offline;
        StatusMessage = "已停止";
    }

    protected abstract Task OnStartAsync(CancellationToken ct);

    protected virtual Task OnStopAsync(CancellationToken ct) => Task.CompletedTask;

    protected void Subscribe(ushort arbitrationId, Func<BusFrame, Task> handler)
    {
        if (Bus is null) return;
        _subscriptions.Add(Bus.Subscribe(arbitrationId, handler));
    }

    protected void SubscribeRange(ushort minId, ushort maxId, Func<BusFrame, Task> handler)
    {
        if (Bus is null) return;
        _subscriptions.Add(Bus.SubscribeRange(minId, maxId, handler));
    }

    protected void Publish(ushort arbitrationId, object? payload = null, BusPriority priority = BusPriority.Normal, string summary = "")
    {
        Bus?.Publish(arbitrationId, NodeId, payload, priority, summary);
    }

    private async Task RunHeartbeatLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(ct))
        {
            Bus?.ReportHeartbeat(NodeId, State, StatusMessage);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _nodeCts?.Dispose();
        GC.SuppressFinalize(this);
    }
}
