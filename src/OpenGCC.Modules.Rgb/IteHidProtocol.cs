using HidSharp;
using OpenGCC.Bus.Payloads;

namespace OpenGCC.Modules.Rgb;

/// <summary>
/// 技嘉主板 ITE USB HID RGB 控制器协议封装（免内核驱动，用户态 HID Feature Report）。
/// 覆盖常见芯片：IT8297 / IT5701 / IT5702 / IT5711 (VID 0x048D)。
/// </summary>
public static class IteHidProtocol
{
    public const int IteVendorId = 0x048D;

    private static readonly Dictionary<int, string> KnownPids = new()
    {
        [0x8297] = "ITE IT8297 (RGB Fusion 2.0)",
        [0x5701] = "ITE IT5701 (RGB Fusion 2.0)",
        [0x5702] = "ITE IT5702 (RGB Fusion 2.0)",
        [0x5711] = "ITE IT5711 (AM5 B850/X870 RGB)"
    };

    public static IReadOnlyList<RgbDeviceInfo> EnumerateDevices()
    {
        var results = new List<RgbDeviceInfo>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dev in DeviceList.Local.GetHidDevices(IteVendorId))
        {
            if (!KnownPids.TryGetValue(dev.ProductID, out var family))
            {
                continue;
            }

            // 筛选支持 64-byte Feature Report 的控制端点
            if (dev.GetMaxFeatureReportLength() < 64)
            {
                continue;
            }

            if (!seenPaths.Add(dev.DevicePath))
            {
                continue;
            }

            string productName;
            try { productName = dev.GetProductName(); }
            catch { productName = family; }

            results.Add(new RgbDeviceInfo(
                dev.DevicePath,
                dev.VendorID,
                dev.ProductID,
                string.IsNullOrWhiteSpace(productName) ? family : productName,
                family,
                true));
        }

        return results;
    }

    /// <summary>
    /// 向 ITE 控制器下发 64-byte RGB Fusion 2.0 兼容 Feature Report。
    /// </summary>
    public static bool ApplyEffect(RgbApplyEffectPayload cmd, out string message)
    {
        var dev = DeviceList.Local.GetHidDevices(IteVendorId)
            .FirstOrDefault(d => string.Equals(d.DevicePath, cmd.DevicePath, StringComparison.OrdinalIgnoreCase));

        if (dev is null)
        {
            message = "找不到这个控制器";
            return false;
        }

        try
        {
            using var stream = dev.Open();
            var reportLen = Math.Max(64, dev.GetMaxFeatureReportLength());
            var packet = new byte[reportLen];

            // Report ID = 0xCC (ITE RGB Fusion 2.0 通用控制头)
            packet[0] = 0xCC;
            // Zone Header (0x20..0x27 代表主板各灯区，此处先以 0x20 主灯区广播并触发 0x28 Apply)
            for (byte zone = 0x20; zone <= 0x27; zone++)
            {
                Array.Clear(packet);
                packet[0] = 0xCC;
                packet[1] = zone;
                packet[2] = (byte)(1 << (zone - 0x20));
                packet[11] = (byte)cmd.Mode;
                packet[12] = cmd.Brightness;
                packet[13] = 0x00;
                // BGR 顺序（技嘉 ITE 经典字节序）
                packet[14] = cmd.Mode == RgbEffectMode.Off ? (byte)0 : cmd.Blue;
                packet[15] = cmd.Mode == RgbEffectMode.Off ? (byte)0 : cmd.Green;
                packet[16] = cmd.Mode == RgbEffectMode.Off ? (byte)0 : cmd.Red;
                packet[22] = (byte)Math.Clamp(100 - cmd.Speed, 1, 100);
                stream.SetFeature(packet);
            }

            // Apply Packet (0xCC 0x28 0xFF)
            Array.Clear(packet);
            packet[0] = 0xCC;
            packet[1] = 0x28;
            packet[2] = 0xFF;
            stream.SetFeature(packet);

            message = "已发送";
            return true;
        }
        catch (Exception ex)
        {
            message = $"发送失败：{ex.Message}";
            return false;
        }
    }
}
