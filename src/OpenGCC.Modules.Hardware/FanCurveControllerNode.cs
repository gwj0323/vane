using OpenGCC.Bus;
using OpenGCC.Bus.Payloads;

namespace OpenGCC.Modules.Hardware;

public sealed record FanCurvePoint(float TempC, float FanPercent);

public sealed record FanCurveConfigPayload(
    bool Enabled,
    IReadOnlyList<FanCurvePoint> Points);

/// <summary>
/// 自动温控曲线模块：
/// 订阅温度遥测，根据用户配置的折线曲线插值计算目标转速，并通过总线广播给风扇执行模块。
/// </summary>
public sealed class FanCurveControllerNode : BusNodeBase
{
    private readonly object _lock = new();
    private readonly Dictionary<string, float> _lastSent = new();
    private bool _enabled;
    private List<FanCurvePoint> _points =
    [
        new(35f, 25f),
        new(50f, 40f),
        new(65f, 60f),
        new(78f, 80f),
        new(88f, 100f)
    ];

    public override string NodeId => "mod.fan.curve";
    public override string DisplayName => "温控曲线";
    public override string Category => "Cooling";

    protected override Task OnStartAsync(CancellationToken ct)
    {
        StatusMessage = "未启用";

        Subscribe(BusArbitrationId.FanCurveUpdateCommand, frame =>
        {
            if (frame.Payload is FanCurveConfigPayload cfg)
            {
                int count;
                lock (_lock)
                {
                    _enabled = cfg.Enabled;
                    if (cfg.Points.Count >= 2)
                    {
                        _points = cfg.Points.OrderBy(p => p.TempC).ToList();
                    }
                    count = _points.Count;
                    // 曲线或开关变化后强制下一帧重新下发
                    _lastSent.Clear();
                }
                StatusMessage = cfg.Enabled ? "已启用" : "未启用";
            }
            return Task.CompletedTask;
        });

        Subscribe(BusArbitrationId.TelemetrySnapshot, frame =>
        {
            if (frame.Payload is not TelemetrySnapshotPayload snap || snap.Temperatures.Count == 0 || snap.FanControls.Count == 0)
            {
                return Task.CompletedTask;
            }

            bool enabled;
            List<FanCurvePoint> points;
            lock (_lock)
            {
                enabled = _enabled;
                points = _points;
            }

            if (!enabled) return Task.CompletedTask;
            if (TemperatureFilters.GetMaxRelevant(snap.Temperatures) is not { } maxTemp) return Task.CompletedTask;

            var targetPercent = MathF.Round(EvaluateCurve(points, maxTemp));
            StatusMessage = $"已启用 · {maxTemp:F0}°C → {targetPercent:F0}%";

            foreach (var ctrl in snap.FanControls)
            {
                // 去重：目标未变且硬件回读值已贴合时不再重复下发（旧实现每 1.5s 每路都发一帧，刷屏总线日志）
                lock (_lock)
                {
                    var unchanged = _lastSent.TryGetValue(ctrl.Id, out var last) && MathF.Abs(last - targetPercent) < 1f;
                    var hardwareInSync = ctrl.Value >= 0f && MathF.Abs(ctrl.Value - targetPercent) <= 3f;
                    if (unchanged && hardwareInSync) continue;
                    _lastSent[ctrl.Id] = targetPercent;
                }

                Publish(
                    BusArbitrationId.FanSetPercentCommand,
                    new FanSetPercentPayload(ctrl.Id, targetPercent),
                    BusPriority.Normal,
                    $"曲线调节 {ctrl.Name} → {targetPercent:F0}%");
            }

            return Task.CompletedTask;
        });

        return Task.CompletedTask;
    }

    public static float EvaluateCurve(IReadOnlyList<FanCurvePoint> points, float temp)
    {
        if (points.Count == 0) return 50f;
        if (temp <= points[0].TempC) return points[0].FanPercent;
        if (temp >= points[^1].TempC) return points[^1].FanPercent;

        for (int i = 0; i < points.Count - 1; i++)
        {
            var a = points[i];
            var b = points[i + 1];
            if (temp >= a.TempC && temp <= b.TempC)
            {
                var ratio = (temp - a.TempC) / Math.Max(0.01f, b.TempC - a.TempC);
                return Math.Clamp(a.FanPercent + ratio * (b.FanPercent - a.FanPercent), 0f, 100f);
            }
        }
        return 50f;
    }
}
