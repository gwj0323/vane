using System.Collections.Concurrent;
using LibreHardwareMonitor.Hardware;
using OpenGCC.Bus;
using OpenGCC.Bus.Payloads;

namespace OpenGCC.Modules.Hardware;

/// <summary>
/// 硬件监控与风扇执行 ECU 节点。
/// 周期采集温度/转速/功耗并广播 0x100 遥测帧；订阅 0x200/0x201/0x010/0x011 控制帧下发 PWM。
/// </summary>
public sealed class HardwareMonitorNode : BusNodeBase
{
    private readonly Computer _computer;
    private readonly UpdateVisitor _visitor = new();
    private readonly ConcurrentDictionary<string, IControl> _fanControls = new();

    // LibreHardwareMonitor 不是线程安全的：轮询线程与总线派发线程（刷新/重载/调速）必须串行访问
    private readonly object _hwLock = new();

    // 用户/曲线最后一次请求的风扇设定（null = BIOS 自动），过温接管解除后据此恢复
    private readonly ConcurrentDictionary<string, float?> _requestedPercent = new();
    private volatile bool _emergencyActive;

    private Task? _pollTask;

    public override string NodeId => "mod.hardware.monitor";
    public override string DisplayName => "硬件监控";
    public override string Category => "Hardware";

    public HardwareMonitorNode()
    {
        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMotherboardEnabled = true,
            IsControllerEnabled = true,
            IsMemoryEnabled = false,
            IsNetworkEnabled = false,
            IsStorageEnabled = false
        };
    }

    protected override Task OnStartAsync(CancellationToken ct)
    {
        lock (_hwLock)
        {
            _computer.Open();
            _computer.Accept(_visitor);
        }

        Subscribe(BusArbitrationId.TelemetryRequestRefresh, _ =>
        {
            PollAndPublish();
            return Task.CompletedTask;
        });

        Subscribe(BusArbitrationId.HardwareReinitialize, _ =>
        {
            try
            {
                lock (_hwLock)
                {
                    _fanControls.Clear();
                    _computer.Close();
                    _computer.Open();
                    _computer.Accept(_visitor);
                }
                StatusMessage = IsPawnIoInstalled() ? "已重新加载" : "已重新加载，仍未找到 PawnIO";
                PollAndPublish();
                if (_emergencyActive) ApplyToAll(100f);
            }
            catch (Exception ex)
            {
                StatusMessage = $"重新加载失败：{ex.Message}";
            }
            return Task.CompletedTask;
        });

        Subscribe(BusArbitrationId.FanSetPercentCommand, frame =>
        {
            if (frame.Payload is FanSetPercentPayload cmd && _fanControls.TryGetValue(cmd.ControlId, out var control))
            {
                var clamped = Math.Clamp(cmd.Percent, 0f, 100f);
                _requestedPercent[cmd.ControlId] = clamped;

                if (_emergencyActive)
                {
                    // 过温接管期间不允许任何指令降低转速，只记录意图，解除后恢复
                    return Task.CompletedTask;
                }

                lock (_hwLock) control.SetSoftware(clamped);
                Publish(BusArbitrationId.FanStateReport, cmd with { Percent = clamped }, BusPriority.Normal, $"风扇 {cmd.ControlId} -> {clamped:F0}%");
            }
            return Task.CompletedTask;
        });

        Subscribe(BusArbitrationId.FanSetAutoCommand, frame =>
        {
            if (frame.Payload is FanSetAutoPayload cmd && _fanControls.TryGetValue(cmd.ControlId, out var control))
            {
                _requestedPercent[cmd.ControlId] = null;
                if (_emergencyActive) return Task.CompletedTask;

                lock (_hwLock) control.SetDefault();
                Publish(BusArbitrationId.FanStateReport, cmd, BusPriority.Normal, $"风扇 {cmd.ControlId} -> BIOS 自动");
            }
            return Task.CompletedTask;
        });

        Subscribe(BusArbitrationId.EmergencyThermalOverride, _ =>
        {
            _emergencyActive = true;
            ApplyToAll(100f);
            StatusMessage = "过温，风扇全速";
            return Task.CompletedTask;
        });

        Subscribe(BusArbitrationId.EmergencyThermalRelease, _ =>
        {
            _emergencyActive = false;
            RestoreRequestedSettings();
            return Task.CompletedTask;
        });

        StatusMessage = $"{_computer.Hardware.Count} 个设备";
        PollAndPublish();
        _pollTask = Task.Run(() => PollLoopAsync(ct), ct);
        return Task.CompletedTask;
    }

    protected override async Task OnStopAsync(CancellationToken ct)
    {
        if (_pollTask is not null)
        {
            try { await _pollTask; } catch (OperationCanceledException) { }
        }

        lock (_hwLock)
        {
            // 退出时将受控风扇交还 BIOS 默认控制，确保安全
            foreach (var control in _fanControls.Values)
            {
                try { control.SetDefault(); } catch { }
            }
            _fanControls.Clear();
            _computer.Close();
        }
    }

    private void ApplyToAll(float percent)
    {
        lock (_hwLock)
        {
            foreach (var control in _fanControls.Values)
            {
                try { control.SetSoftware(percent); } catch { }
            }
        }
    }

    private void RestoreRequestedSettings()
    {
        lock (_hwLock)
        {
            foreach (var (id, control) in _fanControls)
            {
                try
                {
                    if (_requestedPercent.TryGetValue(id, out var requested) && requested is { } pct)
                        control.SetSoftware(pct);
                    else
                        control.SetDefault();
                }
                catch { }
            }
        }
        StatusMessage = "已恢复风扇设置";
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(1500));
        while (await timer.WaitForNextTickAsync(ct))
        {
            PollAndPublish();
        }
    }

    private void PollAndPublish()
    {
        try
        {
            var temps = new List<SensorReading>();
            var fans = new List<SensorReading>();
            var controls = new List<SensorReading>();
            var powers = new List<SensorReading>();
            var loads = new List<SensorReading>();
            int hardwareCount;

            lock (_hwLock)
            {
                _computer.Accept(_visitor);
                hardwareCount = _computer.Hardware.Count;
                foreach (var hw in _computer.Hardware)
                {
                    CollectHardware(hw, temps, fans, controls, powers, loads);
                }
            }

            var driverReady = IsPawnIoInstalled()
                || fans.Count > 0
                || temps.Any(t => t.Value > 0.1f && t.HardwareType is "Cpu" or "SuperIO");
            var snapshot = new TelemetrySnapshotPayload(DateTimeOffset.UtcNow, temps, fans, controls, powers, loads, driverReady);

            if (!_emergencyActive)
            {
                StatusMessage = driverReady
                    ? $"{hardwareCount} 个设备"
                    : "未安装 PawnIO 驱动";
            }

            Publish(
                BusArbitrationId.TelemetrySnapshot,
                snapshot,
                BusPriority.Normal,
                $"温度:{temps.Count} 风扇:{fans.Count} PWM:{controls.Count}");
        }
        catch (Exception ex)
        {
            StatusMessage = $"读取失败：{ex.Message}";
        }
    }

    private void CollectHardware(
        IHardware hardware,
        List<SensorReading> temps,
        List<SensorReading> fans,
        List<SensorReading> controls,
        List<SensorReading> powers,
        List<SensorReading> loads)
    {
        var hwType = hardware.HardwareType.ToString();

        foreach (var sensor in hardware.Sensors)
        {
            var id = sensor.Identifier.ToString();

            // Control 传感器在 BIOS 自动模式下 Value 可能为 null，必须优先采集！
            if (sensor.SensorType == SensorType.Control && sensor.Control is not null)
            {
                _fanControls[id] = sensor.Control;
                var ctrlVal = sensor.Value is { } cv && !float.IsNaN(cv) && sensor.Control.ControlMode != ControlMode.Default ? cv : -1f;
                controls.Add(new SensorReading(id, hardware.Name, sensor.Name, "Control", ctrlVal, "%", true, hwType));
                continue;
            }

            if (sensor.Value is not { } val || float.IsNaN(val)) continue;

            switch (sensor.SensorType)
            {
                case SensorType.Temperature:
                    temps.Add(new SensorReading(id, hardware.Name, sensor.Name, "Temperature", val, "°C", false, hwType));
                    break;
                case SensorType.Fan:
                    fans.Add(new SensorReading(id, hardware.Name, sensor.Name, "Fan", val, "RPM", false, hwType));
                    break;
                case SensorType.Power:
                    powers.Add(new SensorReading(id, hardware.Name, sensor.Name, "Power", val, "W", false, hwType));
                    break;
                case SensorType.Load:
                    loads.Add(new SensorReading(id, hardware.Name, sensor.Name, "Load", val, "%", false, hwType));
                    break;
            }
        }

        foreach (var sub in hardware.SubHardware)
        {
            CollectHardware(sub, temps, fans, controls, powers, loads);
        }
    }

    public static bool IsPawnIoInstalled()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
            if (key is not null) return true;

            return File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "PawnIO.sys"))
                || File.Exists(@"C:\Program Files\PawnIO\PawnIO.sys");
        }
        catch
        {
            return false;
        }
    }

    private sealed class UpdateVisitor : IVisitor
    {
        public void VisitComputer(IComputer computer) => computer.Traverse(this);
        public void VisitHardware(IHardware hardware)
        {
            hardware.Update();
            foreach (var sub in hardware.SubHardware) sub.Accept(this);
        }
        public void VisitSensor(ISensor sensor) { }
        public void VisitParameter(IParameter parameter) { }
    }
}
