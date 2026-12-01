namespace OpenGCC.Bus;

public enum BusPriority : byte
{
    Critical = 0, // 紧急安全仲裁（过温保护等）
    High     = 1, // 用户实时控制指令
    Normal   = 2, // 常规遥测数据
    Low      = 3  // 心跳与诊断日志
}

/// <summary>
/// CAN 风格的总线报文帧。
/// 所有模块间通信均通过此统一帧结构流转，彻底解耦发送方与接收方。
/// </summary>
public sealed record BusFrame(
    long SequenceNumber,
    ushort ArbitrationId,
    string SourceNodeId,
    BusPriority Priority,
    DateTimeOffset Timestamp,
    object? Payload,
    string Summary = "")
{
    public string ArbitrationIdHex => $"0x{ArbitrationId:X3}";
    public string ArbitrationName => BusArbitrationId.GetName(ArbitrationId);
    public string TimestampText => Timestamp.ToLocalTime().ToString("HH:mm:ss.fff");
}
