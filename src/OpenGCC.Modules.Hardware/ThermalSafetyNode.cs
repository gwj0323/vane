using OpenGCC.Bus;
using OpenGCC.Bus.Payloads;

namespace OpenGCC.Modules.Hardware;

/// <summary>
/// 独立热安全仲裁 ECU：
/// 不直接依赖任何硬件库，仅订阅总线上的 0x100 温度遥测帧。
/// 当关键温度超过安全阈值时，发出最高优先级 0x010 EmergencyThermalOverride 报文接管风扇。
/// </summary>
public sealed class ThermalSafetyNode : BusNodeBase
{
    public float EmergencyThresholdCelsius { get; set; } = 95f;
    private bool _overrideActive;

    public override string NodeId => "mod.safety.thermal";
    public override string DisplayName => "过温保护";
    public override string Category => "Safety";

    protected override Task OnStartAsync(CancellationToken ct)
    {
        StatusMessage = $"阈值 {EmergencyThresholdCelsius:F0}°C";

        // 设置页运行时调整阈值；限制在 70–105°C，防止误设成过低（风扇一直满速）或过高（失去保护意义）
        Subscribe(BusArbitrationId.ThermalThresholdSetCommand, frame =>
        {
            if (frame.Payload is float threshold)
            {
                EmergencyThresholdCelsius = Math.Clamp(threshold, 70f, 105f);
                if (!_overrideActive)
                {
                    StatusMessage = $"阈值 {EmergencyThresholdCelsius:F0}°C";
                }
            }
            return Task.CompletedTask;
        });

        Subscribe(BusArbitrationId.TelemetrySnapshot, frame =>
        {
            if (frame.Payload is not TelemetrySnapshotPayload snapshot || snapshot.Temperatures.Count == 0)
            {
                return Task.CompletedTask;
            }

            if (TemperatureFilters.GetMaxRelevant(snapshot.Temperatures) is not { } maxTemp)
            {
                return Task.CompletedTask;
            }

            if (maxTemp >= EmergencyThresholdCelsius && !_overrideActive)
            {
                _overrideActive = true;
                StatusMessage = $"已触发（{maxTemp:F0}°C）";
                Publish(
                    BusArbitrationId.EmergencyThermalOverride,
                    maxTemp,
                    BusPriority.Critical,
                    $"过温紧急接管: {maxTemp:F1}°C >= {EmergencyThresholdCelsius:F0}°C");
            }
            else if (maxTemp < EmergencyThresholdCelsius - 5f && _overrideActive)
            {
                _overrideActive = false;
                StatusMessage = $"已恢复（{maxTemp:F0}°C）";
                // 通知执行端恢复用户设定，否则风扇会永久停留在 100%
                Publish(
                    BusArbitrationId.EmergencyThermalRelease,
                    maxTemp,
                    BusPriority.Critical,
                    $"解除过温接管: {maxTemp:F1}°C");
            }

            return Task.CompletedTask;
        });

        return Task.CompletedTask;
    }
}
