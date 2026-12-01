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
    byte Speed = 50);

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
