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

    // ───────────────────────── 协议常量 ─────────────────────────
    // 64 字节 Feature Report，Report ID 0xCC。效果包布局（小端）：
    //   [1] 灯区头  [2..5] 灯区掩码  [11] 效果类型  [12] 最大亮度(0–255)  [13] 最小亮度
    //   [14..17] 颜色0（B,G,R,0）  [22..29] 4 个 uint16 时长（毫秒）  [30..33] 效果参数
    // 参考 OpenRGB 社区对 RGB Fusion 2 USB 协议的整理（仅参考字段含义，未使用其代码）。

    private const byte ReportId = 0xCC;
    private const byte CmdApply = 0x28;
    private const byte CmdQueryInfo = 0x60;
    private const byte CmdDisableLampArray = 0x48;
    private const byte CmdBeatMode = 0x31;
    private const byte SupportsLampArrayFlag = 0x02;

    private const byte TypeNone = 0, TypeStatic = 1, TypePulse = 2, TypeBlinking = 3, TypeColorCycle = 4;

    /// <summary>IT5711 比旧芯片多 3 个灯区（头 0x90–0x92，掩码第 8–10 位）。</summary>
    public static bool HasExtendedZones(int productId) => productId == 0x5711;

    /// <summary>需要写入的灯区：(灯区头, 掩码位序号)。</summary>
    public static IEnumerable<(byte Header, int Bit)> ZonesFor(int productId)
    {
        for (int i = 0; i < 8; i++) yield return ((byte)(0x20 + i), i);
        if (HasExtendedZones(productId))
        {
            for (int i = 8; i < 11; i++) yield return ((byte)(0x90 + i - 8), i);
        }
    }

    /// <summary>构造单个灯区的效果包（纯函数，便于测试）。</summary>
    public static byte[] BuildEffectPacket(RgbApplyEffectPayload cmd, byte zoneHeader, int zoneBit)
    {
        var p = new byte[64];
        p[0] = ReportId;
        p[1] = zoneHeader;
        WriteUInt32(p, 2, 1u << zoneBit);

        var off = cmd.Mode == RgbEffectMode.Off;
        p[11] = cmd.Mode switch
        {
            RgbEffectMode.Static => TypeStatic,
            RgbEffectMode.Pulse => TypePulse,
            RgbEffectMode.Flash => TypeBlinking,
            RgbEffectMode.ColorCycle => TypeColorCycle,
            _ => TypeNone
        };
        // 界面亮度 0–100% → 协议 0–255
        p[12] = off ? (byte)0 : (byte)Math.Round(Math.Clamp((int)cmd.Brightness, 0, 100) * 2.55);
        p[13] = 0;

        if (!off)
        {
            var (r, g, b) = TransformColor(cmd.Red, cmd.Green, cmd.Blue, cmd.ChannelOrder, cmd.GammaCorrect);
            p[14] = b;
            p[15] = g;
            p[16] = r;
        }

        // 速度 1–100（越大越快）→ 毫秒时长；旧实现把速度当 1 字节写进去，动画只有几十毫秒，所以除常亮外都看不出效果
        var t = (Math.Clamp((int)cmd.Speed, 1, 100) - 1) / 99.0; // 0 = 最慢, 1 = 最快
        switch (cmd.Mode)
        {
            case RgbEffectMode.Pulse:
            {
                var fade = (ushort)Math.Round(2400 - t * 2000);     // 渐亮 / 渐暗 2400–400 ms
                WriteUInt16(p, 22, fade);
                WriteUInt16(p, 24, fade);
                WriteUInt16(p, 26, 200);                            // 最亮处停留
                break;
            }
            case RgbEffectMode.Flash:
            {
                WriteUInt16(p, 22, 100);                            // 亮
                WriteUInt16(p, 24, 100);                            // 灭
                WriteUInt16(p, 26, (ushort)Math.Round(2500 - t * 1800)); // 两次闪烁的间隔 2500–700 ms
                break;
            }
            case RgbEffectMode.ColorCycle:
            {
                var step = (ushort)Math.Round(3000 - t * 2600);     // 每种颜色 3000–400 ms
                WriteUInt16(p, 22, step);
                WriteUInt16(p, 24, (ushort)Math.Max(100, step - 200));
                p[30] = 7;                                          // 循环 7 种颜色
                break;
            }
        }

        return p;
    }

    /// <summary>
    /// 屏幕颜色 → 灯珠颜色。
    /// 伽马：屏幕颜色按 sRGB（约 2.2）编码，LED 亮度与 PWM 值是线性的，
    /// 直接写入会让中间值偏亮、颜色发白发黄（例如橙色 #FF6400 在灯上接近黄色）。
    /// 通道顺序：返回值是要写进协议 R/G/B 位置的数值，使接线不同的灯珠显示出想要的颜色。
    /// </summary>
    public static (byte R, byte G, byte B) TransformColor(byte red, byte green, byte blue, RgbChannelOrder order, bool gammaCorrect)
    {
        if (gammaCorrect)
        {
            red = Gamma(red);
            green = Gamma(green);
            blue = Gamma(blue);
        }

        // 灯珠在协议的第 1/2/3 个通道位置上分别接的是哪种颜色
        return order switch
        {
            RgbChannelOrder.Rbg => (red, blue, green),
            RgbChannelOrder.Grb => (green, red, blue),
            RgbChannelOrder.Gbr => (green, blue, red),
            RgbChannelOrder.Brg => (blue, red, green),
            RgbChannelOrder.Bgr => (blue, green, red),
            _ => (red, green, blue)
        };
    }

    private static byte Gamma(byte v) => (byte)Math.Round(255 * Math.Pow(v / 255.0, 2.2));

    /// <summary>提交包：让控制器应用掩码内灯区的新效果。</summary>
    public static byte[] BuildApplyPacket(int productId)
    {
        var p = new byte[64];
        p[0] = ReportId;
        p[1] = CmdApply;
        WriteUInt32(p, 2, HasExtendedZones(productId) ? 0x07FFu : 0xFFu);
        return p;
    }

    /// <summary>
    /// 向 ITE 控制器下发灯效：初始化 → 逐灯区写效果包 → 提交。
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
            // Windows 要求 Feature Report 缓冲区长度与设备声明的长度一致（可能是 65：含 Report ID）
            var reportLen = Math.Max(64, dev.GetMaxFeatureReportLength());
            byte[] Fit(byte[] p) => p.Length == reportLen ? p : p.Concat(new byte[reportLen - p.Length]).ToArray();

            Initialize(stream, reportLen);

            foreach (var (header, bit) in ZonesFor(dev.ProductID))
            {
                stream.SetFeature(Fit(BuildEffectPacket(cmd, header, bit)));
            }
            stream.SetFeature(Fit(BuildApplyPacket(dev.ProductID)));

            message = "已发送";
            return true;
        }
        catch (Exception ex)
        {
            message = $"发送失败：{ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// 初始化：读取芯片信息；芯片支持时关闭 Windows "动态光效"(Lamp Array) 接管，并关闭随音乐律动模式。
    /// 动态光效开启时会覆盖这里写入的动画效果。
    /// </summary>
    private static void Initialize(HidStream stream, int reportLen)
    {
        try
        {
            stream.SetFeature(Command(CmdQueryInfo, 0, reportLen));
            var info = new byte[reportLen];
            info[0] = ReportId;
            stream.GetFeature(info);
            if ((info[11] & SupportsLampArrayFlag) != 0)
            {
                stream.SetFeature(Command(CmdDisableLampArray, 0, reportLen));
            }
        }
        catch
        {
            // 读取芯片信息失败不影响后续写入
        }

        stream.SetFeature(Command(CmdBeatMode, 0, reportLen));
    }

    private static byte[] Command(byte command, byte value, int length)
    {
        var p = new byte[length];
        p[0] = ReportId;
        p[1] = command;
        p[2] = value;
        return p;
    }

    private static void WriteUInt16(byte[] p, int offset, ushort value)
    {
        p[offset] = (byte)value;
        p[offset + 1] = (byte)(value >> 8);
    }

    private static void WriteUInt32(byte[] p, int offset, uint value)
    {
        p[offset] = (byte)value;
        p[offset + 1] = (byte)(value >> 8);
        p[offset + 2] = (byte)(value >> 16);
        p[offset + 3] = (byte)(value >> 24);
    }
}
