using HidSharp;
using LibreHardwareMonitor.Hardware;
using OpenGCC.Bus;
using OpenGCC.Bus.Payloads;
using OpenGCC.Modules.Hardware;
using OpenGCC.Modules.Rgb;
using OpenGCC.Modules.System;
using Xunit;
using Xunit.Abstractions;

namespace OpenGCC.Tests;

public sealed class BusAndHardwareTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Hardware")]
    public void Probe_Ite_Hid_Endpoints()
    {
        var supported = IteHidProtocol.EnumerateDevices();
        output.WriteLine($"IteHidProtocol.EnumerateDevices() returned: {supported.Count}");
        foreach (var s in supported)
        {
            output.WriteLine($"  Supported: {s.ControllerFamily} PID=0x{s.ProductId:X4} Path={s.DevicePath}");
        }
        Assert.NotEmpty(supported);

        // 实测打开 IT5711 并下发一次 Feature Report（静默验证 HID 通信是否报错）
        var ok = IteHidProtocol.ApplyEffect(new RgbApplyEffectPayload(supported[0].DevicePath, RgbEffectMode.Static, 255, 100, 0, 100, 50), out var msg);
        output.WriteLine($"  ApplyEffect result: ok={ok}, msg={msg}");
        Assert.True(ok, msg);
    }

    [Fact]
    [Trait("Category", "Hardware")]
    public void Probe_LibreHardwareMonitor_0_9_6()
    {
        var computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMotherboardEnabled = true,
            IsControllerEnabled = true
        };
        computer.Open();
        try
        {
            Assert.NotEmpty(computer.Hardware);
            foreach (var hw in computer.Hardware)
            {
                hw.Update();
                output.WriteLine($"[{hw.HardwareType}] {hw.Name} (Sensors={hw.Sensors.Length}, SubHw={hw.SubHardware.Length})");
                foreach (var sub in hw.SubHardware)
                {
                    sub.Update();
                    output.WriteLine($"  Sub: [{sub.HardwareType}] {sub.Name} (Sensors={sub.Sensors.Length})");
                }
            }
        }
        finally
        {
            computer.Close();
        }
    }

    [Fact]
    [Trait("Category", "Hardware")]
    public async Task SystemMaintenanceNode_DoesNotFalseMatch_WindowsServices()
    {
        await using var bus = new CanMessageBus();
        var tcs = new TaskCompletionSource<IReadOnlyList<GccServiceInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);

        bus.Subscribe(BusArbitrationId.GccServicesReport, frame =>
        {
            if (frame.Payload is IReadOnlyList<GccServiceInfo> list) tcs.TrySetResult(list);
            return Task.CompletedTask;
        });

        await bus.RegisterAndStartNodeAsync(new SystemMaintenanceNode());
        var services = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        foreach (var s in services)
        {
            output.WriteLine($"Matched Gigabyte service: {s.ServiceName} ({s.DisplayName}) [{s.Status}]");
        }

        Assert.DoesNotContain(services, s => s.ServiceName.Equals("NgcCtnrSvc", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    [Trait("Category", "Hardware")]
    public async Task PowerModeNode_CanReadAndSwitchPowerPlan()
    {
        await using var bus = new CanMessageBus();
        var firstReport = new TaskCompletionSource<IReadOnlyList<PowerPlanInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var switchStatus = new TaskCompletionSource<NodeStatusPayload>(TaskCreationOptions.RunContinuationsAsynchronously);

        bus.Subscribe(BusArbitrationId.PowerPlanListReport, frame =>
        {
            if (frame.Payload is IReadOnlyList<PowerPlanInfo> plans) firstReport.TrySetResult(plans);
            return Task.CompletedTask;
        });

        bus.Subscribe(BusArbitrationId.NodeStatusChanged, frame =>
        {
            if (frame.SourceNodeId == "mod.system.power" && frame.Payload is NodeStatusPayload p && p.Message.Contains("已切换"))
                switchStatus.TrySetResult(p);
            return Task.CompletedTask;
        });

        await bus.RegisterAndStartNodeAsync(new PowerModeNode());
        var plans = await firstReport.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var original = plans.FirstOrDefault(p => p.IsActive);
        Assert.NotNull(original);

        // 切换到同一方案以验证 PowerSetActiveScheme 返回成功且不破坏用户当前设置
        bus.Publish(BusArbitrationId.PowerPlanSetCommand, "test", new PowerPlanSetPayload(original!.SchemeGuid), BusPriority.High);
        var status = await switchStatus.Task.WaitAsync(TimeSpan.FromSeconds(5));
        output.WriteLine($"Power switch result: {status.Message}");
        Assert.Contains("已切换电源计划", status.Message);
    }

    [Fact]
    [Trait("Category", "Hardware")]
    public void PawnIo_IsDetected_WhenInstalled()
    {
        Assert.True(HardwareMonitorNode.IsPawnIoInstalled(), "PawnIO 已安装在本机，IsPawnIoInstalled() 必须返回 true");
    }

    [Fact]
    public void FanCurve_Evaluates_Correctly()
    {
        List<FanCurvePoint> pts = [new(30, 20), new(60, 50), new(90, 100)];
        Assert.Equal(20f, FanCurveControllerNode.EvaluateCurve(pts, 20f));
        Assert.Equal(35f, FanCurveControllerNode.EvaluateCurve(pts, 45f));
        Assert.Equal(75f, FanCurveControllerNode.EvaluateCurve(pts, 75f));
        Assert.Equal(100f, FanCurveControllerNode.EvaluateCurve(pts, 95f));
    }

    [Fact]
    public async Task MessageBus_Priority_And_SafetyOverride_Works()
    {
        await using var bus = new CanMessageBus();
        var overrideTriggered = new TaskCompletionSource<float>(TaskCreationOptions.RunContinuationsAsynchronously);

        bus.Subscribe(BusArbitrationId.EmergencyThermalOverride, frame =>
        {
            if (frame.Payload is float temp) overrideTriggered.TrySetResult(temp);
            return Task.CompletedTask;
        });

        await bus.RegisterAndStartNodeAsync(new ThermalSafetyNode { EmergencyThresholdCelsius = 90f });

        var hotSnap = new TelemetrySnapshotPayload(
            DateTimeOffset.UtcNow,
            [new SensorReading("cpu", "CPU", "Package", "Temperature", 93f, "°C")],
            [], [], [], []);

        bus.Publish(BusArbitrationId.TelemetrySnapshot, "test", hotSnap);

        var completed = await Task.WhenAny(overrideTriggered.Task, Task.Delay(2000));
        Assert.Same(overrideTriggered.Task, completed);
        Assert.Equal(93f, await overrideTriggered.Task);
    }
}
