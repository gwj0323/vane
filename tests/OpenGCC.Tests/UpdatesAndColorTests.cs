using OpenGCC.Bus.Payloads;
using OpenGCC.Modules.Rgb;
using OpenGCC.Modules.Updates;
using Xunit;

namespace OpenGCC.Tests;

/// <summary>更新检查的解析逻辑与 RGB 颜色校准的纯逻辑测试。</summary>
public sealed class UpdatesAndColorTests
{
    [Theory]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData("1.2", "1.2.0")]
    [InlineData("V2.0.1-beta", "2.0.1")]
    [InlineData(" v0.3.0 ", "0.3.0")]
    public void ParseTag_AcceptsCommonTagFormats(string tag, string expected) =>
        Assert.Equal(Version.Parse(expected), UpdateChecks.ParseTag(tag));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    public void ParseTag_RejectsNonVersions(string? tag) => Assert.Null(UpdateChecks.ParseTag(tag));

    [Fact]
    public void ParseDriverUpdatesJson_ReadsArray()
    {
        var list = UpdateChecks.ParseDriverUpdatesJson(
            """[{"Title":"Realtek Audio","Class":"MEDIA","Date":"2026-05-01"},{"Title":"Intel Net","Class":null,"Date":""}]""");

        Assert.Equal(2, list.Count);
        Assert.Equal("Realtek Audio", list[0].Title);
        Assert.Equal("MEDIA", list[0].DriverClass);
        Assert.Equal("", list[1].DriverClass);
    }

    [Fact]
    public void ParseDriverUpdatesJson_EmptyArray() => Assert.Empty(UpdateChecks.ParseDriverUpdatesJson("[]"));

    [Theory]
    [InlineData("NVIDIA GeForce RTX 4070", "NVIDIA", true)]
    [InlineData("Microsoft Basic Display Adapter", "Microsoft", false)]
    [InlineData("WireGuard VPN Adapter", "WireGuard", false)]
    [InlineData("Hyper-V Virtual Ethernet", "Contoso", false)]
    [InlineData("", "Realtek", false)]
    public void IsRelevantDriver_FiltersSystemAndVirtualDevices(string name, string provider, bool expected) =>
        Assert.Equal(expected, UpdateChecks.IsRelevantDriver(name, provider));

    [Fact]
    public void TransformColor_DefaultsArePassThrough() =>
        Assert.Equal(((byte)0x11, (byte)0x22, (byte)0x33), IteHidProtocol.TransformColor(0x11, 0x22, 0x33, RgbChannelOrder.Rgb, false));

    [Fact]
    public void TransformColor_GammaDarkensMidtones_KeepsEnds()
    {
        // 橙色 #FF6400：绿色通道 100 → 约 33，灯上才不会偏黄
        var (r, g, b) = IteHidProtocol.TransformColor(255, 100, 0, RgbChannelOrder.Rgb, true);
        Assert.Equal(255, r);
        Assert.InRange(g, 30, 36);
        Assert.Equal(0, b);
    }

    [Theory]
    [InlineData(RgbChannelOrder.Grb, 0, 255, 0)]   // 灯珠第 1 通道接的是绿：想要红色就写在第 2 个位置
    [InlineData(RgbChannelOrder.Brg, 0, 255, 0)]
    [InlineData(RgbChannelOrder.Bgr, 0, 0, 255)]
    [InlineData(RgbChannelOrder.Gbr, 0, 0, 255)]
    [InlineData(RgbChannelOrder.Rbg, 255, 0, 0)]
    public void TransformColor_PureRedLandsOnTheRedWire(RgbChannelOrder order, int r, int g, int b) =>
        Assert.Equal(((byte)r, (byte)g, (byte)b), IteHidProtocol.TransformColor(255, 0, 0, order, false));

    [Fact]
    public void EffectPacket_AppliesCalibration()
    {
        var cmd = new RgbApplyEffectPayload("path", RgbEffectMode.Static, 255, 0, 0, ChannelOrder: RgbChannelOrder.Grb);
        var p = IteHidProtocol.BuildEffectPacket(cmd, 0x20, 0);
        Assert.Equal(0, p[14]);    // B
        Assert.Equal(255, p[15]);  // G 位置，接的是红色灯芯
        Assert.Equal(0, p[16]);    // R
    }
}
