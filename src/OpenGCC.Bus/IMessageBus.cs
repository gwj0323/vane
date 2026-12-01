namespace OpenGCC.Bus;

/// <summary>
/// 仿 CAN 总线核心接口。支持基于 Arbitration ID 的精准订阅、范围掩码过滤、全局抓包和 ECU 管理。
/// </summary>
public interface IMessageBus : IAsyncDisposable
{
    void Publish(ushort arbitrationId, string sourceNodeId, object? payload = null, BusPriority priority = BusPriority.Normal, string summary = "");

    IDisposable Subscribe(ushort arbitrationId, Func<BusFrame, Task> handler);
    IDisposable SubscribeRange(ushort minId, ushort maxId, Func<BusFrame, Task> handler);
    IDisposable SubscribeAll(Func<BusFrame, Task> handler);

    Task RegisterAndStartNodeAsync(IBusNode node, CancellationToken cancellationToken = default);
    IReadOnlyList<EcuNodeInfo> GetRegisteredNodes();
    IReadOnlyList<BusFrame> GetRecentFrames(int maxCount = 200);
    void ReportHeartbeat(string nodeId, EcuNodeState state, string statusMessage);
}
