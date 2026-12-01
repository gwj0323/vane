using OpenGCC.Bus;
using OpenGCC.Modules.Hardware;
using OpenGCC.Modules.Rgb;
using OpenGCC.Modules.System;

namespace OpenGCC.Service;

public sealed class BusHostWorker(IMessageBus bus, ILogger<BusHostWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Vane 风翎 CAN 总线守护服务启动中...");

        IBusNode[] nodes =
        [
            new HardwareMonitorNode(),
            new FanCurveControllerNode(),
            new ThermalSafetyNode(),
            new RgbControllerNode(),
            new PowerModeNode(),
            new SystemMaintenanceNode(),
            new OpenGCC.Modules.Updates.UpdateNode()
        ];

        foreach (var node in nodes)
        {
            await bus.RegisterAndStartNodeAsync(node, stoppingToken);
            logger.LogInformation("ECU 已挂载: {NodeId} ({DisplayName}) -> {State}", node.NodeId, node.DisplayName, node.State);
        }

        await Task.Delay(Timeout.Infinite, stoppingToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await bus.DisposeAsync();
        await base.StopAsync(cancellationToken);
    }
}
