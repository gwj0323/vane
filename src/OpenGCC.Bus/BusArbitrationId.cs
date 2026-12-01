namespace OpenGCC.Bus;

/// <summary>
/// 仿汽车 CAN DBC 的标准报文仲裁 ID 表。
/// 数值越小，仲裁优先级越高（与真实 CAN 总线规则一致）。
/// </summary>
public static class BusArbitrationId
{
    // === 0x000 - 0x0FF: 紧急与安全仲裁 ===
    public const ushort EmergencyThermalOverride = 0x010;
    public const ushort EmergencyThermalRelease  = 0x011;
    public const ushort SafetyFaultAlert         = 0x020;
    public const ushort ThermalThresholdSetCommand = 0x030;

    // === 0x100 - 0x1FF: 硬件遥测广播 ===
    public const ushort TelemetrySnapshot        = 0x100;
    public const ushort TelemetryRequestRefresh  = 0x101;
    public const ushort HardwareReinitialize     = 0x102;

    // === 0x200 - 0x2FF: 风扇与温控 ECU ===
    public const ushort FanSetPercentCommand     = 0x200;
    public const ushort FanSetAutoCommand        = 0x201;
    public const ushort FanCurveUpdateCommand    = 0x210;
    public const ushort FanStateReport           = 0x220;

    // === 0x300 - 0x3FF: RGB 灯效 ECU ===
    public const ushort RgbDevicesReport         = 0x300;
    public const ushort RgbApplyEffectCommand    = 0x301;
    public const ushort RgbRequestScanCommand    = 0x302;

    // === 0x400 - 0x4FF: 性能与电源 ECU ===
    public const ushort PowerPlanListReport      = 0x400;
    public const ushort PowerPlanSetCommand      = 0x401;
    public const ushort PowerPlanRequestCommand  = 0x402;

    // === 0x500 - 0x5FF: 系统信息 / BIOS / GCC 清理 ECU ===
    public const ushort SystemInfoReport         = 0x500;
    public const ushort SystemInfoRequestCommand = 0x501;
    public const ushort GccServicesReport        = 0x510;
    public const ushort GccServicesScanCommand   = 0x511;
    public const ushort GccServiceActionCommand  = 0x512;

    // === 0x600 - 0x6FF: 更新检查 ===
    public const ushort AppUpdateCheckCommand     = 0x600;
    public const ushort AppUpdateReport           = 0x601;
    public const ushort DriverUpdateSearchCommand = 0x610;
    public const ushort DriverUpdatesReport       = 0x611;
    public const ushort InstalledDriversRequest   = 0x620;
    public const ushort InstalledDriversReport    = 0x621;

    // === 0x700 - 0x7FF: 总线诊断与心跳 ===
    public const ushort NodeHeartbeat            = 0x700;
    public const ushort NodeStatusChanged        = 0x701;

    public static string GetName(ushort id) => id switch
    {
        EmergencyThermalOverride => nameof(EmergencyThermalOverride),
        EmergencyThermalRelease  => nameof(EmergencyThermalRelease),
        SafetyFaultAlert         => nameof(SafetyFaultAlert),
        ThermalThresholdSetCommand => nameof(ThermalThresholdSetCommand),
        TelemetrySnapshot        => nameof(TelemetrySnapshot),
        TelemetryRequestRefresh  => nameof(TelemetryRequestRefresh),
        HardwareReinitialize     => nameof(HardwareReinitialize),
        FanSetPercentCommand     => nameof(FanSetPercentCommand),
        FanSetAutoCommand        => nameof(FanSetAutoCommand),
        FanCurveUpdateCommand    => nameof(FanCurveUpdateCommand),
        FanStateReport           => nameof(FanStateReport),
        RgbDevicesReport         => nameof(RgbDevicesReport),
        RgbApplyEffectCommand    => nameof(RgbApplyEffectCommand),
        RgbRequestScanCommand    => nameof(RgbRequestScanCommand),
        PowerPlanListReport      => nameof(PowerPlanListReport),
        PowerPlanSetCommand      => nameof(PowerPlanSetCommand),
        PowerPlanRequestCommand  => nameof(PowerPlanRequestCommand),
        SystemInfoReport         => nameof(SystemInfoReport),
        SystemInfoRequestCommand => nameof(SystemInfoRequestCommand),
        GccServicesReport        => nameof(GccServicesReport),
        GccServicesScanCommand   => nameof(GccServicesScanCommand),
        GccServiceActionCommand  => nameof(GccServiceActionCommand),
        AppUpdateCheckCommand     => nameof(AppUpdateCheckCommand),
        AppUpdateReport           => nameof(AppUpdateReport),
        DriverUpdateSearchCommand => nameof(DriverUpdateSearchCommand),
        DriverUpdatesReport       => nameof(DriverUpdatesReport),
        InstalledDriversRequest   => nameof(InstalledDriversRequest),
        InstalledDriversReport    => nameof(InstalledDriversReport),
        NodeHeartbeat            => nameof(NodeHeartbeat),
        NodeStatusChanged        => nameof(NodeStatusChanged),
        _                        => $"Custom_0x{id:X3}"
    };
}
