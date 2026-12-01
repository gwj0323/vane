using System.Text.RegularExpressions;
using OpenGCC.Bus.Payloads;

namespace OpenGCC.Modules.Hardware;

/// <summary>
/// 一个风扇接口：把同一芯片、同一序号的转速传感器和 PWM 控制配成一对。
/// </summary>
/// <param name="Key">稳定标识（芯片路径 + 序号），用于保存用户自定义名称。</param>
/// <param name="DefaultName">默认显示名：传感器自带的具体名称，或"风扇 N"。</param>
public sealed record FanChannel(
    string Key,
    string DefaultName,
    string HardwareName,
    int Index,
    SensorReading? Rpm,
    SensorReading? Control)
{
    public bool HasRpmSensor => Rpm is not null;
    public bool IsSpinning => Rpm is { Value: > 0 };
    public bool IsControllable => Control is not null;
    /// <summary>当前 PWM 百分比；BIOS 自动模式或不可控时为 null。</summary>
    public float? ControlPercent => Control is { Value: >= 0 } c ? c.Value : null;
}

public static partial class FanChannels
{
    // LibreHardwareMonitor 的标识形如 /lpc/it8696e/0/fan/2 与 /lpc/it8696e/0/control/2
    [GeneratedRegex(@"^(?<base>.+)/(?<kind>fan|control)/(?<index>\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex IdPattern();

    // 没有主板专属配置时，传感器名只是 "Fan #1" / "Fan Control #1"
    [GeneratedRegex(@"^Fan( Control)? #\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex GenericNamePattern();

    public static IReadOnlyList<FanChannel> Build(IEnumerable<SensorReading> fans, IEnumerable<SensorReading> controls)
    {
        var map = new Dictionary<string, (SensorReading? Rpm, SensorReading? Control, string Base, int Index, string Hardware, string HardwareType)>();

        void Add(SensorReading s, bool isControl)
        {
            var m = IdPattern().Match(s.Id);
            var (baseId, index) = m.Success ? (m.Groups["base"].Value, int.Parse(m.Groups["index"].Value)) : (s.Id, 0);
            var key = $"{baseId}#{index}";
            map.TryGetValue(key, out var entry);
            entry.Base = baseId;
            entry.Index = index;
            entry.Hardware = s.HardwareName;
            entry.HardwareType = s.HardwareType;
            if (isControl) entry.Control = s; else entry.Rpm = s;
            map[key] = entry;
        }

        foreach (var f in fans) Add(f, isControl: false);
        foreach (var c in controls) Add(c, isControl: true);

        return map
            .Select(kv => new FanChannel(
                kv.Key,
                DefaultNameFor(kv.Value.Rpm ?? kv.Value.Control!, kv.Value.Index, kv.Value.HardwareType),
                kv.Value.Hardware,
                kv.Value.Index,
                kv.Value.Rpm,
                kv.Value.Control))
            .OrderBy(c => c.HardwareName.Contains("GPU", StringComparison.OrdinalIgnoreCase) || c.HardwareName.Contains("Graphics", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(c => c.HardwareName, StringComparer.Ordinal)
            .ThenBy(c => c.Index)
            .ToList();
    }

    private static string DefaultNameFor(SensorReading sensor, int index, string hardwareType)
    {
        if (hardwareType.StartsWith("Gpu", StringComparison.Ordinal))
        {
            return index == 0 ? "显卡风扇" : $"显卡风扇 {index + 1}";
        }

        // 主板有专属配置时 LibreHardwareMonitor 会给出 "CPU Fan" 之类的具体名称，直接用
        var name = sensor.Name.Trim();
        return GenericNamePattern().IsMatch(name) ? $"风扇 {index + 1}" : name;
    }
}
