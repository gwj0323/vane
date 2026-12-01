using OpenGCC.Bus;
using OpenGCC.Bus.Payloads;
using OpenGCC.Modules.Hardware;
using Xunit;

namespace OpenGCC.Tests;

/// <summary>纯逻辑测试：不访问真实硬件，可在任何机器 / CI 上运行。</summary>
public sealed class BusLogicTests
{
    private const ushort FlushId = 0x7FE;

    private static SensorReading Temp(string name, float value, string hwType = "Cpu") =>
        new("t/" + name, "Test CPU", name, "Temperature", value, "°C", false, hwType);

    private static SensorReading Ctrl(string id, float value) =>
        new(id, "SuperIO", id, "Control", value, "%", true, "SuperIO");

    private static TelemetrySnapshotPayload Snap(float temp, params SensorReading[] controls) =>
        new(DateTimeOffset.UtcNow, [Temp("Package", temp)], [], controls, [], []);

    /// <summary>
    /// 等待总线把此前所有普通帧（及其处理过程中派生的帧）派发完。
    /// 发两轮哨兵：第一轮保证原始帧已处理，第二轮保证处理时新入队的帧也已处理。
    /// </summary>
    private static async Task FlushAsync(CanMessageBus bus)
    {
        for (int round = 0; round < 2; round++)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var sub = bus.Subscribe(FlushId, _ => { tcs.TrySetResult(); return Task.CompletedTask; });
            bus.Publish(FlushId, "test");
            await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public void TemperatureFilters_Ignore_NonTemperatureAndInvalidReadings()
    {
        SensorReading[] temps =
        [
            Temp("CPU Core #1 Distance to TjMax", 70f),
            Temp("Temperature #3", 127f, "SuperIO"),
            Temp("Temperature #4", 0f, "SuperIO"),
            Temp("CPU Package", 61.5f)
        ];

        Assert.Equal(61.5f, TemperatureFilters.GetMaxRelevant(temps));
        Assert.Null(TemperatureFilters.GetMaxRelevant([Temp("Temperature #3", 127f)]));
    }

    [Theory]
    [InlineData("AMD Radeon(TM) Graphics", "GpuAmd", 0)]
    [InlineData("AMD Radeon 780M Graphics", "GpuAmd", 0)]
    [InlineData("Intel(R) UHD Graphics 770", "GpuIntel", 0)]
    [InlineData("Intel(R) Iris(R) Xe Graphics", "GpuIntel", 0)]
    [InlineData("Intel(R) Arc(TM) A770 Graphics", "GpuIntel", 2)]
    [InlineData("AMD Radeon RX 7900 XTX", "GpuAmd", 2)]
    [InlineData("NVIDIA GeForce RTX 4080", "GpuNvidia", 2)]
    public void GpuSelector_Ranks_IntegratedBelowDiscrete(string name, string type, int expected)
    {
        Assert.Equal(expected, GpuSelector.Rank(name, type));
    }

    [Fact]
    public void GpuSelector_PrefersDiscrete_EvenWhenIntegratedListedFirst()
    {
        // 与本机实测顺序一致：Ryzen 核显排在 Arc A770 前面
        SensorReading[] readings =
        [
            Temp("Package", 55f),
            Temp("GPU Core", 41f, "GpuAmd") with { HardwareName = "AMD Radeon(TM) Graphics" },
            Temp("GPU Core", 48f, "GpuIntel") with { HardwareName = "Intel(R) Arc(TM) A770 Graphics" }
        ];

        Assert.Equal("Intel(R) Arc(TM) A770 Graphics", GpuSelector.PickPrimaryGpuName(readings));
        Assert.Equal("AMD Radeon(TM) Graphics", GpuSelector.PickPrimaryGpuName(readings[..2]));
        Assert.Null(GpuSelector.PickPrimaryGpuName(readings[..1]));
    }

    [Fact]
    public async Task ThermalSafety_PublishesRelease_AfterCoolingBelowHysteresis()
    {
        await using var bus = new CanMessageBus();
        var overrides = 0;
        var released = new TaskCompletionSource<float>(TaskCreationOptions.RunContinuationsAsynchronously);
        bus.Subscribe(BusArbitrationId.EmergencyThermalOverride, _ => { Interlocked.Increment(ref overrides); return Task.CompletedTask; });
        bus.Subscribe(BusArbitrationId.EmergencyThermalRelease, f => { if (f.Payload is float t) released.TrySetResult(t); return Task.CompletedTask; });

        await bus.RegisterAndStartNodeAsync(new ThermalSafetyNode { EmergencyThresholdCelsius = 90f });

        bus.Publish(BusArbitrationId.TelemetrySnapshot, "test", Snap(93f));
        bus.Publish(BusArbitrationId.TelemetrySnapshot, "test", Snap(94f));   // 持续过温不重复触发
        bus.Publish(BusArbitrationId.TelemetrySnapshot, "test", Snap(87f));   // 回差区间内，不解除
        await FlushAsync(bus);
        Assert.Equal(1, overrides);
        Assert.False(released.Task.IsCompleted);

        bus.Publish(BusArbitrationId.TelemetrySnapshot, "test", Snap(80f));
        Assert.Equal(80f, await released.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task ThermalSafety_IgnoresBogusSuperIoReading()
    {
        await using var bus = new CanMessageBus();
        var overrides = 0;
        bus.Subscribe(BusArbitrationId.EmergencyThermalOverride, _ => { Interlocked.Increment(ref overrides); return Task.CompletedTask; });
        await bus.RegisterAndStartNodeAsync(new ThermalSafetyNode());

        var snap = new TelemetrySnapshotPayload(DateTimeOffset.UtcNow,
            [Temp("Temperature #3", 127f, "SuperIO"), Temp("CPU Package", 50f)], [], [], [], []);
        bus.Publish(BusArbitrationId.TelemetrySnapshot, "test", snap);
        await FlushAsync(bus);

        Assert.Equal(0, overrides);
    }

    [Fact]
    public async Task FanCurve_DoesNotRepublish_UnchangedTarget()
    {
        await using var bus = new CanMessageBus();
        var commands = new List<FanSetPercentPayload>();
        bus.Subscribe(BusArbitrationId.FanSetPercentCommand, f =>
        {
            if (f.Payload is FanSetPercentPayload p) lock (commands) commands.Add(p);
            return Task.CompletedTask;
        });

        await bus.RegisterAndStartNodeAsync(new FanCurveControllerNode());
        bus.Publish(BusArbitrationId.FanCurveUpdateCommand, "test",
            new FanCurveConfigPayload(true, [new(30, 20), new(60, 50), new(90, 100)]));

        // 第一帧：硬件仍在 BIOS 自动(-1) → 下发 35%
        bus.Publish(BusArbitrationId.TelemetrySnapshot, "test", Snap(45f, Ctrl("fan1", -1f)));
        await FlushAsync(bus);
        // 第二帧：硬件已回读 35%，温度不变 → 不应重复下发
        bus.Publish(BusArbitrationId.TelemetrySnapshot, "test", Snap(45f, Ctrl("fan1", 35f)));
        await FlushAsync(bus);
        // 第三帧：温度上升 → 目标 50%，应重新下发
        bus.Publish(BusArbitrationId.TelemetrySnapshot, "test", Snap(60f, Ctrl("fan1", 35f)));
        await FlushAsync(bus);

        lock (commands)
        {
            Assert.Equal([35f, 50f], commands.Select(c => c.Percent));
        }
    }

    [Fact]
    public async Task Bus_NodeStatusFrame_UpdatesDiagnosticsImmediately()
    {
        await using var bus = new CanMessageBus();
        var node = new FanCurveControllerNode();
        await bus.RegisterAndStartNodeAsync(node);

        bus.Publish(BusArbitrationId.NodeStatusChanged, node.NodeId,
            new NodeStatusPayload(node.NodeId, node.DisplayName, EcuNodeState.Faulted, "模拟故障"));

        var info = Assert.Single(bus.GetRegisteredNodes());
        Assert.Equal(EcuNodeState.Faulted, info.State);
        Assert.Equal("模拟故障", info.StatusMessage);
    }

    [Fact]
    public async Task Bus_DisposeTwice_DoesNotThrow_AndIgnoresLatePublish()
    {
        var bus = new CanMessageBus();
        await bus.RegisterAndStartNodeAsync(new ThermalSafetyNode());
        await bus.DisposeAsync();
        await bus.DisposeAsync();
        bus.Publish(BusArbitrationId.TelemetrySnapshot, "late", Snap(99f));
    }

    [Fact]
    public async Task Bus_CriticalFrames_OvertakeQueuedNormalFrames()
    {
        await using var bus = new CanMessageBus();
        var order = new List<ushort>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        bus.SubscribeAll(async f =>
        {
            if (f.ArbitrationId == 0x7F0) { await gate.Task; return; } // 阻塞派发线程，让后续帧排队
            lock (order) order.Add(f.ArbitrationId);
            if (order.Count == 3) done.TrySetResult();
        });

        bus.Publish(0x7F0, "test");
        await Task.Delay(50);
        bus.Publish(BusArbitrationId.TelemetrySnapshot, "test");
        bus.Publish(BusArbitrationId.FanStateReport, "test");
        bus.Publish(BusArbitrationId.EmergencyThermalOverride, "test", 99f, BusPriority.Critical);
        gate.SetResult();

        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(BusArbitrationId.EmergencyThermalOverride, order[0]);
    }
}
