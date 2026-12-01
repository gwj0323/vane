using OpenGCC.Bus.Payloads;

namespace OpenGCC.Modules.Hardware;

/// <summary>
/// 温度传感器筛选：排除不是真实温度的读数，供过温保护与温控曲线共用。
/// </summary>
public static class TemperatureFilters
{
    /// <summary>超过此值视为 Super I/O 未接探头时的无效读数（常见 127°C / 128°C）。</summary>
    public const float MaxPlausibleCelsius = 125f;

    public static bool IsRelevant(SensorReading reading) =>
        reading.Value > 0.1f
        && reading.Value < MaxPlausibleCelsius
        // Intel "Distance to TjMax" 是余量而非温度；"TjMax" 是常量上限
        && !reading.Name.Contains("Distance", StringComparison.OrdinalIgnoreCase)
        && !reading.Name.Contains("TjMax", StringComparison.OrdinalIgnoreCase);

    /// <summary>返回有效温度中的最大值；没有有效读数时返回 null。</summary>
    public static float? GetMaxRelevant(IEnumerable<SensorReading> temperatures)
    {
        float? max = null;
        foreach (var t in temperatures)
        {
            if (!IsRelevant(t)) continue;
            if (max is null || t.Value > max) max = t.Value;
        }
        return max;
    }
}
