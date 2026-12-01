using System.Text.RegularExpressions;
using OpenGCC.Bus.Payloads;

namespace OpenGCC.Modules.Hardware;

/// <summary>
/// 多显卡系统（如 Ryzen 核显 + 独显）中挑选"主显卡"：独显优先于核显。
/// LibreHardwareMonitor 不提供"是否集成"标志，只能按型号名称推断。
/// </summary>
public static partial class GpuSelector
{
    // 核显常见命名："AMD Radeon(TM) Graphics"、"Radeon 780M Graphics"、"Intel(R) UHD/Iris Xe Graphics"、"Intel(R) Graphics"
    [GeneratedRegex(@"Radeon(\(TM\))?\s+(\d{3,4}M\s+)?Graphics|Radeon\s+Vega|UHD|Iris|^Intel\(R\)\s+Graphics", RegexOptions.IgnoreCase)]
    private static partial Regex IntegratedNamePattern();

    // 明确是独显的命名
    [GeneratedRegex(@"\bArc\b|\bRX\s?\d|GeForce|RTX|Quadro|Radeon\s+Pro", RegexOptions.IgnoreCase)]
    private static partial Regex DiscreteNamePattern();

    /// <summary>2 = 明确独显，1 = 无法判断，0 = 明确核显。</summary>
    public static int Rank(string hardwareName, string hardwareType)
    {
        if (hardwareType == "GpuNvidia" || DiscreteNamePattern().IsMatch(hardwareName)) return 2;
        if (IntegratedNamePattern().IsMatch(hardwareName)) return 0;
        return 1;
    }

    /// <summary>从读数中挑出主显卡的硬件名称；没有 GPU 读数时返回 null。同分时保持传感器原始顺序。</summary>
    public static string? PickPrimaryGpuName(IEnumerable<SensorReading> readings) =>
        readings
            .Where(r => r.HardwareType.StartsWith("Gpu", StringComparison.Ordinal))
            .Select((r, index) => (r.HardwareName, Rank: Rank(r.HardwareName, r.HardwareType), index))
            .OrderByDescending(x => x.Rank)
            .ThenBy(x => x.index)
            .Select(x => x.HardwareName)
            .FirstOrDefault();
}
