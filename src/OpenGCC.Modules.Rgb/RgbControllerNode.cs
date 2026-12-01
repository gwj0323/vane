using OpenGCC.Bus;
using OpenGCC.Bus.Payloads;

namespace OpenGCC.Modules.Rgb;

/// <summary>
/// 技嘉主板 RGB 灯效控制 ECU 节点。
/// </summary>
public sealed class RgbControllerNode : BusNodeBase
{
    public override string NodeId => "mod.rgb.ite";
    public override string DisplayName => "RGB";
    public override string Category => "Lighting";

    protected override Task OnStartAsync(CancellationToken ct)
    {
        Subscribe(BusArbitrationId.RgbRequestScanCommand, _ =>
        {
            ScanAndPublish();
            return Task.CompletedTask;
        });

        Subscribe(BusArbitrationId.RgbApplyEffectCommand, frame =>
        {
            if (frame.Payload is RgbApplyEffectPayload cmd)
            {
                var ok = IteHidProtocol.ApplyEffect(cmd, out var msg);
                StatusMessage = msg;
                Publish(
                    BusArbitrationId.NodeStatusChanged,
                    new NodeStatusPayload(NodeId, DisplayName, ok ? EcuNodeState.Online : EcuNodeState.Faulted, msg),
                    BusPriority.Normal,
                    msg);
            }
            return Task.CompletedTask;
        });

        ScanAndPublish();
        return Task.CompletedTask;
    }

    private void ScanAndPublish()
    {
        var devices = IteHidProtocol.EnumerateDevices();
        StatusMessage = devices.Count > 0
            ? devices[0].ControllerFamily
            : "未检测到控制器";

        Publish(
            BusArbitrationId.RgbDevicesReport,
            devices,
            BusPriority.Normal,
            $"RGB 扫描完成: {devices.Count} 个设备");
    }
}
