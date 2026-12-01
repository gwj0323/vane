using OpenGCC.Bus.Payloads;
using OpenGCC.Modules.Hardware;
using OpenGCC.Modules.Rgb;
using Xunit;

namespace OpenGCC.Tests;

/// <summary>RGB 协议包与风扇接口配对的纯逻辑测试（不访问硬件）。</summary>
public sealed class RgbAndFanTests
{
    private static RgbApplyEffectPayload Cmd(RgbEffectMode mode, byte speed = 50, byte brightness = 100) =>
        new("path", mode, 0x11, 0x22, 0x33, brightness, speed);

    private static int U16(byte[] p, int offset) => p[offset] | (p[offset + 1] << 8);

    [Fact]
    public void StaticPacket_HasHeaderMaskColorAndFullBrightness()
    {
        var p = IteHidProtocol.BuildEffectPacket(Cmd(RgbEffectMode.Static), 0x23, 3);

        Assert.Equal(64, p.Length);
        Assert.Equal(0xCC, p[0]);
        Assert.Equal(0x23, p[1]);
        Assert.Equal(1 << 3, p[2]);
        Assert.Equal(1, p[11]);          // 常亮
        Assert.Equal(255, p[12]);        // 100% → 255
        Assert.Equal(0x33, p[14]);       // B
        Assert.Equal(0x22, p[15]);       // G
        Assert.Equal(0x11, p[16]);       // R
        Assert.Equal(0, U16(p, 22));     // 常亮不需要时长
    }

    [Fact]
    public void PulsePacket_UsesMillisecondFadeTimes_AndFasterIsShorter()
    {
        var slow = IteHidProtocol.BuildEffectPacket(Cmd(RgbEffectMode.Pulse, speed: 1), 0x20, 0);
        var fast = IteHidProtocol.BuildEffectPacket(Cmd(RgbEffectMode.Pulse, speed: 100), 0x20, 0);

        Assert.Equal(2, slow[11]);
        Assert.Equal(2400, U16(slow, 22));
        Assert.Equal(2400, U16(slow, 24));
        Assert.Equal(200, U16(slow, 26));
        Assert.Equal(400, U16(fast, 22));
    }

    [Fact]
    public void FlashPacket_HasShortOnOffAndLongerGap()
    {
        var p = IteHidProtocol.BuildEffectPacket(Cmd(RgbEffectMode.Flash, speed: 1), 0x20, 0);
        Assert.Equal(3, p[11]);
        Assert.Equal(100, U16(p, 22));
        Assert.Equal(100, U16(p, 24));
        Assert.Equal(2500, U16(p, 26));
    }

    [Fact]
    public void ColorCyclePacket_CyclesSevenColors()
    {
        var p = IteHidProtocol.BuildEffectPacket(Cmd(RgbEffectMode.ColorCycle, speed: 1), 0x20, 0);
        Assert.Equal(4, p[11]);
        Assert.Equal(3000, U16(p, 22));
        Assert.Equal(2800, U16(p, 24));
        Assert.Equal(7, p[30]);
    }

    [Fact]
    public void OffPacket_HasNoColorOrBrightness()
    {
        var p = IteHidProtocol.BuildEffectPacket(Cmd(RgbEffectMode.Off), 0x20, 0);
        Assert.Equal(0, p[11]);
        Assert.Equal(0, p[12]);
        Assert.Equal(0, p[14] | p[15] | p[16]);
    }

    [Fact]
    public void It5711_HasExtendedZonesAndWiderApplyMask()
    {
        Assert.Equal(11, IteHidProtocol.ZonesFor(0x5711).Count());
        Assert.Equal(8, IteHidProtocol.ZonesFor(0x5702).Count());
        Assert.Contains(IteHidProtocol.ZonesFor(0x5711), z => z.Header == 0x92 && z.Bit == 10);

        var apply5711 = IteHidProtocol.BuildApplyPacket(0x5711);
        Assert.Equal(0x28, apply5711[1]);
        Assert.Equal(0xFF, apply5711[2]);
        Assert.Equal(0x07, apply5711[3]);
        Assert.Equal(0x00, IteHidProtocol.BuildApplyPacket(0x5702)[3]);
    }

    private static SensorReading Fan(string id, string name, float rpm, string hw = "ITE IT8696E", string type = "SuperIO") =>
        new(id, hw, name, "Fan", rpm, "RPM", false, type);

    private static SensorReading Ctrl(string id, string name, float pct, string hw = "ITE IT8696E", string type = "SuperIO") =>
        new(id, hw, name, "Control", pct, "%", true, type);

    [Fact]
    public void FanChannels_PairRpmWithControlByChipAndIndex()
    {
        var channels = FanChannels.Build(
            [Fan("/lpc/it8696e/0/fan/0", "Fan #1", 2491), Fan("/lpc/it8696e/0/fan/2", "Fan #3", 0)],
            [Ctrl("/lpc/it8696e/0/control/0", "Fan Control #1", 45), Ctrl("/lpc/it8696e/0/control/2", "Fan Control #3", -1)]);

        Assert.Equal(2, channels.Count);
        var first = channels[0];
        Assert.Equal("风扇 1", first.DefaultName);
        Assert.Equal(2491, first.Rpm!.Value);
        Assert.Equal(45, first.ControlPercent);
        Assert.True(first.IsSpinning);

        var third = channels[1];
        Assert.Equal("风扇 3", third.DefaultName);
        Assert.False(third.IsSpinning);
        Assert.Null(third.ControlPercent);   // BIOS 自动
        Assert.True(third.IsControllable);
    }

    [Fact]
    public void FanChannels_KeepSpecificSensorNames_AndLabelGpuFans()
    {
        var channels = FanChannels.Build(
            [Fan("/lpc/it8696e/0/fan/1", "CPU Optional Fan", 900),
             Fan("/gpu-intel/0/fan/0", "GPU Fan", 1121, "Intel(R) Arc(TM) A770 Graphics", "GpuIntel")],
            []);

        Assert.Contains(channels, c => c.DefaultName == "CPU Optional Fan");
        Assert.Contains(channels, c => c.DefaultName == "显卡风扇");
        Assert.Equal("显卡风扇", channels[^1].DefaultName);   // 显卡风扇排在主板风扇之后
    }
}
