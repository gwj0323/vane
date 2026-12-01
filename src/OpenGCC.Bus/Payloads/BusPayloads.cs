namespace OpenGCC.Bus.Payloads;

public sealed record NodeStatusPayload(
    string NodeId,
    string DisplayName,
    EcuNodeState State,
    string Message);

public sealed record SensorReading(
    string Id,
    string HardwareName,
    string Name,
    string SensorType,
    float Value,
    string Unit,
    bool IsControllable = false,
    string HardwareType = "");

public sealed record TelemetrySnapshotPayload(
    DateTimeOffset CapturedAt,
    IReadOnlyList<SensorReading> Temperatures,
    IReadOnlyList<SensorReading> Fans,
    IReadOnlyList<SensorReading> FanControls,
    IReadOnlyList<SensorReading> Powers,
    IReadOnlyList<SensorReading> Loads,
    bool IsHardwareDriverReady = true);

public sealed record FanSetPercentPayload(string ControlId, float Percent);
public sealed record FanSetAutoPayload(string ControlId);

public sealed record RgbDeviceInfo(
    string DevicePath,
    int VendorId,
    int ProductId,
    string ProductName,
    string ControllerFamily,
    bool IsSupported);

public enum RgbEffectMode : byte
{
    Static   = 1,
    Pulse    = 2,
    Flash    = 3,
    ColorCycle = 4,
    Off      = 0
}

public sealed record RgbApplyEffectPayload(
    string DevicePath,
    RgbEffectMode Mode,
    byte Red,
    byte Green,
    byte Blue,
    byte Brightness = 100,
    byte Speed = 50,
    RgbChannelOrder ChannelOrder = RgbChannelOrder.Rgb,
    bool GammaCorrect = false);

/// <summary>
/// 灯珠实际的通道接线顺序。部分 ARGB 灯带/风扇不是标准 RGB 顺序（常见 GRB），
/// 不纠正时会出现“选红亮绿”之类的错色。
/// </summary>
public enum RgbChannelOrder : byte
{
    Rgb, Rbg, Grb, Gbr, Brg, Bgr
}

public sealed record PowerPlanInfo(Guid SchemeGuid, string Name, bool IsActive);
public sealed record PowerPlanSetPayload(Guid SchemeGuid);

public sealed record SystemInfoPayload(
    string MotherboardManufacturer,
    string MotherboardProduct,
    string BiosVersion,
    string BiosReleaseDate,
    IReadOnlyList<string> Gpus);

public sealed record GccServiceInfo(
    string ServiceName,
    string DisplayName,
    string Status,
    string StartType);

public enum GccServiceAction
{
    Stop,
    Start,
    Disable
}

public sealed record GccServiceActionPayload(string ServiceName, GccServiceAction Action);

// ───── 更新检查 ─────

/// <summary>Vane 版本检查结果。Latest 为 null 时看 Error。</summary>
public sealed record AppUpdateInfo(string Current, string? Latest, string? ReleaseUrl, bool HasUpdate, string? Error);

public sealed record DriverUpdateInfo(string Title, string DriverClass, string Date);

/// <summary>Windows 更新里尚未安装的驱动；Error 非空表示查询失败。</summary>
public sealed record DriverUpdatesResult(IReadOnlyList<DriverUpdateInfo> Updates, string? Error, DateTimeOffset CheckedAt);

public sealed record InstalledDriverInfo(string DeviceClass, string DeviceName, string Version, string Date, string Provider);
