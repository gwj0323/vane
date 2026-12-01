using System.Collections.Concurrent;
using System.Threading.Channels;

namespace OpenGCC.Bus;

/// <summary>
/// 内存高速 CAN 总线实现：
/// - 优先级仲裁队列（Critical 帧优先派发）
/// - Acceptance Filter 订阅匹配（单 ID / ID 区间 / 全局抓包）
/// - 环形缓冲区 Sniffer（用于总线监控器实时回放与诊断）
/// </summary>
public sealed class CanMessageBus : IMessageBus
{
    private sealed record Subscription(Guid Id, ushort MinId, ushort MaxId, Func<BusFrame, Task> Handler);

    private readonly Channel<BusFrame> _criticalChannel = Channel.CreateUnbounded<BusFrame>();
    private readonly Channel<BusFrame> _normalChannel = Channel.CreateUnbounded<BusFrame>();
    private readonly ConcurrentDictionary<Guid, Subscription> _subscriptions = new();
    private readonly ConcurrentDictionary<string, IBusNode> _nodes = new();
    private readonly ConcurrentDictionary<string, EcuNodeInfo> _nodeInfos = new();
    private readonly ConcurrentQueue<BusFrame> _traceRingBuffer = new();
    private readonly CancellationTokenSource _cts = new();
    // 单一唤醒信号：替代每轮新建两个 WaitToReadAsync 任务（旧实现会不断泄漏未完成的等待任务）
    private readonly SemaphoreSlim _frameSignal = new(0);
    private readonly Task _dispatchTask;
    private const int MaxTraceFrames = 500;
    private long _sequence;
    private int _disposed;

    public CanMessageBus()
    {
        _dispatchTask = Task.Run(() => DispatchLoopAsync(_cts.Token));
    }

    public void Publish(ushort arbitrationId, string sourceNodeId, object? payload = null, BusPriority priority = BusPriority.Normal, string summary = "")
    {
        if (Volatile.Read(ref _disposed) == 1) return;

        var seq = Interlocked.Increment(ref _sequence);
        var frame = new BusFrame(
            seq,
            arbitrationId,
            sourceNodeId,
            priority,
            DateTimeOffset.UtcNow,
            payload,
            string.IsNullOrWhiteSpace(summary) ? BusArbitrationId.GetName(arbitrationId) : summary);

        // 写入环形抓包缓冲区
        _traceRingBuffer.Enqueue(frame);
        while (_traceRingBuffer.Count > MaxTraceFrames)
        {
            _traceRingBuffer.TryDequeue(out _);
        }

        // 节点状态报文同步刷新诊断表，避免模块列表要等下一次 5s 心跳才更新
        if (payload is Payloads.NodeStatusPayload status && _nodes.TryGetValue(status.NodeId, out var node))
        {
            _nodeInfos[status.NodeId] = new EcuNodeInfo(node.NodeId, node.DisplayName, node.Category, status.State, DateTimeOffset.UtcNow, status.Message);
        }

        // 模拟 CAN 仲裁：高优先级（Critical / ID < 0x100）进入快车道
        var written = priority == BusPriority.Critical || arbitrationId < 0x100
            ? _criticalChannel.Writer.TryWrite(frame)
            : _normalChannel.Writer.TryWrite(frame);

        if (written)
        {
            _frameSignal.Release();
        }
    }

    public IDisposable Subscribe(ushort arbitrationId, Func<BusFrame, Task> handler)
        => SubscribeRange(arbitrationId, arbitrationId, handler);

    public IDisposable SubscribeRange(ushort minId, ushort maxId, Func<BusFrame, Task> handler)
    {
        var sub = new Subscription(Guid.NewGuid(), minId, maxId, handler);
        _subscriptions[sub.Id] = sub;
        return new Unsubscriber(_subscriptions, sub.Id);
    }

    public IDisposable SubscribeAll(Func<BusFrame, Task> handler)
        => SubscribeRange(0x000, 0xFFF, handler);

    public async Task RegisterAndStartNodeAsync(IBusNode node, CancellationToken cancellationToken = default)
    {
        _nodes[node.NodeId] = node;
        _nodeInfos[node.NodeId] = new EcuNodeInfo(node.NodeId, node.DisplayName, node.Category, EcuNodeState.Starting, DateTimeOffset.UtcNow, "初始化中");
        await node.StartAsync(this, cancellationToken);
        ReportHeartbeat(node.NodeId, node.State, node.StatusMessage);
    }

    public IReadOnlyList<EcuNodeInfo> GetRegisteredNodes()
        => _nodeInfos.Values.OrderBy(n => n.NodeId).ToList();

    public IReadOnlyList<BusFrame> GetRecentFrames(int maxCount = 200)
        => _traceRingBuffer.Reverse().Take(maxCount).ToList();

    public void ReportHeartbeat(string nodeId, EcuNodeState state, string statusMessage)
    {
        if (_nodes.TryGetValue(nodeId, out var node))
        {
            _nodeInfos[nodeId] = new EcuNodeInfo(node.NodeId, node.DisplayName, node.Category, state, DateTimeOffset.UtcNow, statusMessage);
        }
    }

    private async Task DispatchLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // 优先排空所有 Critical 帧
                while (_criticalChannel.Reader.TryRead(out var criticalFrame))
                {
                    await DispatchFrameAsync(criticalFrame);
                }

                if (_normalChannel.Reader.TryRead(out var normalFrame))
                {
                    await DispatchFrameAsync(normalFrame);
                    continue;
                }

                // 等待任意通道有新帧到达（每帧 Release 一次，多余的计数只会导致一次空转检查）
                await _frameSignal.WaitAsync(ct);
            }
        }
        catch (OperationCanceledException)
        {
            // 正常关闭
        }
    }

    private async Task DispatchFrameAsync(BusFrame frame)
    {
        foreach (var sub in _subscriptions.Values)
        {
            if (frame.ArbitrationId >= sub.MinId && frame.ArbitrationId <= sub.MaxId)
            {
                try
                {
                    await sub.Handler(frame);
                }
                catch
                {
                    // 单个 ECU 处理异常不得拖垮整个总线
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        // 幂等：窗口关闭与 DI 容器（Service 宿主）都可能各调用一次
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;

        foreach (var node in _nodes.Values)
        {
            try { await node.StopAsync(); } catch { }
        }

        await _cts.CancelAsync();
        _criticalChannel.Writer.TryComplete();
        _normalChannel.Writer.TryComplete();

        try { await _dispatchTask; } catch { }
        _cts.Dispose();
    }

    private sealed class Unsubscriber(ConcurrentDictionary<Guid, Subscription> dict, Guid id) : IDisposable
    {
        public void Dispose() => dict.TryRemove(id, out _);
    }
}
