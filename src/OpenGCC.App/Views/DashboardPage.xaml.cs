using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using OpenGCC.App.Services;
using OpenGCC.Bus;
using OpenGCC.Bus.Payloads;
using OpenGCC.Modules.Hardware;
using Windows.UI;

namespace OpenGCC.App.Views;

/// <summary>传感器明细行，支持就地更新数值（避免每次刷新重建列表）。</summary>
public sealed class ObservableSensorItem : ObservableObject
{
    public string Key { get; }
    public string Name { get; }
    public string Hardware { get; }

    private string _valueText;
    public string ValueText
    {
        get => _valueText;
        set => SetProperty(ref _valueText, value);
    }

    public ObservableSensorItem(string key, string name, string hardware, string valueText)
    {
        Key = key;
        Name = name;
        Hardware = hardware;
        _valueText = valueText;
    }
}

public sealed partial class DashboardPage : Page
{
    private sealed record SensorRow(string Key, string Name, string Hardware, string ValueText);

    private static readonly Guid PowerSaverGuid = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    private static readonly Guid BalancedGuid = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid HighPerfGuid = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly (string Label, Guid Plan, float FanPercent)[] Scenarios =
    [
        ("静音", PowerSaverGuid, 35f),
        ("均衡", BalancedGuid, 55f),
        ("全速", HighPerfGuid, 100f)
    ];

    private static readonly Color Good = ColorHelper.FromArgb(255, 16, 185, 129);
    private static readonly Color Warn = ColorHelper.FromArgb(255, 245, 158, 11);
    private static readonly Color Hot = ColorHelper.FromArgb(255, 239, 68, 68);
    private static readonly Color Idle = ColorHelper.FromArgb(255, 107, 114, 128);
    private static readonly Color Accent = ColorHelper.FromArgb(255, 255, 100, 0);
    private static readonly Color Sky = ColorHelper.FromArgb(255, 56, 189, 248);
    private static readonly Color Violet = ColorHelper.FromArgb(255, 139, 92, 246);

    private readonly List<IDisposable> _subs = [];
    private readonly ObservableCollection<ObservableSensorItem> _tempItems = [];
    private readonly ObservableCollection<ObservableSensorItem> _fanItems = [];
    private readonly ObservableCollection<ObservableSensorItem> _powerItems = [];

    private IReadOnlyList<SensorReading> _lastFanControls = [];
    private bool _emergencyActive;
    private bool? _isNarrowLayout;

    public DashboardPage()
    {
        InitializeComponent();
        TempList.ItemsSource = _tempItems;
        FanList.ItemsSource = _fanItems;
        PowerList.ItemsSource = _powerItems;

        QuickModes.SetItems(Scenarios.Select(s => s.Label).ToArray());
        QuickModes.SelectionChanged += (_, i) => ApplyScenario(i);

        CpuSpark.Minimum = 20; CpuSpark.Maximum = 100; CpuSpark.LineColor = Accent;
        GpuSpark.Minimum = 20; GpuSpark.Maximum = 100; GpuSpark.LineColor = Accent;
        FanSpark.Maximum = 2000; FanSpark.AutoExpand = true; FanSpark.LineColor = Sky;
        PowerSpark.Maximum = 150; PowerSpark.AutoExpand = true; PowerSpark.LineColor = Violet;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        _subs.Add(App.Bus.Subscribe(BusArbitrationId.SystemInfoReport, frame =>
        {
            if (frame.Payload is SystemInfoPayload info)
            {
                DispatcherQueue.TryEnqueue(() =>
                    BoardLine.Text = $"{info.MotherboardProduct}  ·  BIOS {info.BiosVersion}（{info.BiosReleaseDate}）");
            }
            return Task.CompletedTask;
        }));

        _subs.Add(App.Bus.Subscribe(BusArbitrationId.TelemetrySnapshot, frame =>
        {
            if (frame.Payload is TelemetrySnapshotPayload snap)
            {
                _lastFanControls = snap.FanControls;
                DispatcherQueue.TryEnqueue(() => UpdateTelemetry(snap));
            }
            return Task.CompletedTask;
        }));

        _subs.Add(App.Bus.Subscribe(BusArbitrationId.PowerPlanListReport, frame =>
        {
            if (frame.Payload is IReadOnlyList<PowerPlanInfo> plans)
            {
                var active = plans.FirstOrDefault(p => p.IsActive)?.SchemeGuid;
                DispatcherQueue.TryEnqueue(() =>
                    QuickModes.SelectedIndex = Array.FindIndex(Scenarios, s => s.Plan == active));
            }
            return Task.CompletedTask;
        }));

        _subs.Add(App.Bus.SubscribeRange(BusArbitrationId.EmergencyThermalOverride, BusArbitrationId.EmergencyThermalRelease, frame =>
        {
            var active = frame.ArbitrationId == BusArbitrationId.EmergencyThermalOverride;
            var temp = frame.Payload is float t ? t : float.NaN;
            DispatcherQueue.TryEnqueue(() =>
            {
                _emergencyActive = active;
                ShowAction(
                    active ? $"温度达到 {temp:F0}°C，风扇已全速运行" : $"温度回落到 {temp:F0}°C，风扇已恢复",
                    active ? "降温后会自动恢复原来的风扇设置。" : "",
                    active ? InfoBarSeverity.Error : InfoBarSeverity.Success);
            });
            return Task.CompletedTask;
        }));

        App.Bus.Publish(BusArbitrationId.SystemInfoRequestCommand, "ui.dashboard", null, BusPriority.High, "读取平台信息");
        App.Bus.Publish(BusArbitrationId.PowerPlanRequestCommand, "ui.dashboard", null, BusPriority.High, "读取当前电源计划");
        App.Bus.Publish(BusArbitrationId.TelemetryRequestRefresh, "ui.dashboard", null, BusPriority.High, "刷新硬件遥测");
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        foreach (var s in _subs) s.Dispose();
        _subs.Clear();
        base.OnNavigatedFrom(e);
    }

    // ───────────────────────── 遥测刷新 ─────────────────────────

    private void UpdateTelemetry(TelemetrySnapshotPayload snap)
    {
        DriverInfoBar.IsOpen = !snap.IsHardwareDriverReady;

        // CPU：按硬件类型筛选（Intel Arc 显卡名称也含 "Intel"，不能按名称判断）
        var cpuTemps = snap.Temperatures.Where(t => t.HardwareType == "Cpu" && TemperatureFilters.IsRelevant(t)).ToList();
        var cpuTemp = PickByName(cpuTemps, "Package", "Tctl/Tdie", "Tdie", "Tctl", "Core Max", "Core Average");
        if (cpuTemp is not null)
        {
            SetMetric(CpuValue, $"{cpuTemp.Value:F0}", TempColor(cpuTemp.Value));
            CpuSpark.Push(cpuTemp.Value);
            var cpuLoad = snap.Loads.FirstOrDefault(l => l.HardwareType == "Cpu" && l.Name.Contains("Total", StringComparison.OrdinalIgnoreCase));
            CpuSub.Text = cpuLoad is not null ? $"负载 {cpuLoad.Value:F0}%" : cpuTemp.Name;
        }
        else
        {
            SetMetric(CpuValue, "--", null);
            CpuSub.Text = snap.IsHardwareDriverReady ? "需要管理员权限" : "需要 PawnIO 驱动";
        }

        // GPU：核显 + 独显并存时取独显
        var primaryGpu = GpuSelector.PickPrimaryGpuName(snap.Temperatures.Where(TemperatureFilters.IsRelevant).Concat(snap.Powers));
        var gpuTemps = snap.Temperatures.Where(t => t.HardwareName == primaryGpu && TemperatureFilters.IsRelevant(t)).ToList();
        var gpuTemp = PickByName(gpuTemps, "GPU Core", "GPU Temperature", "GPU");
        if (gpuTemp is not null)
        {
            SetMetric(GpuValue, $"{gpuTemp.Value:F0}", TempColor(gpuTemp.Value));
            GpuSpark.Push(gpuTemp.Value);
            GpuSub.Text = ShortGpuName(gpuTemp.HardwareName);
        }
        else
        {
            SetMetric(GpuValue, "--", null);
            GpuSub.Text = "无显卡温度";
        }

        // 风扇：按接口配对转速与 PWM；0 RPM 的接口单独汇总，不混在列表里
        var channels = FanChannels.Build(snap.Fans, snap.FanControls).Where(c => c.HasRpmSensor).ToList();
        var spinning = channels.Where(c => c.IsSpinning).ToList();
        if (spinning.Count > 0)
        {
            var top = spinning.MaxBy(c => c.Rpm!.Value)!;
            SetMetric(FanValue, $"{top.Rpm!.Value:F0}", null);
            FanSpark.Push(top.Rpm.Value);
            FanSub.Text = spinning.Count > 1
                ? $"{AppSettings.Current.FanName(top)}（{spinning.Count} 个风扇中最快）"
                : AppSettings.Current.FanName(top);
        }
        else
        {
            SetMetric(FanValue, "--", null);
            FanSub.Text = channels.Count > 0 ? "风扇都没有转动" : "无转速读数";
        }

        // 功耗：CPU 封装 + 主显卡各取一路，避免子项重复累加
        if (snap.Powers.Count > 0)
        {
            var cpuPower = PickByName(snap.Powers.Where(p => p.HardwareType == "Cpu").ToList(), "Package")?.Value ?? 0f;
            var gpuPowers = snap.Powers.Where(p => p.HardwareName == primaryGpu).ToList();
            var gpuPower = PickByName(gpuPowers, "GPU Package", "GPU Power", "GPU Total", "GPU Board Power")?.Value
                ?? (gpuPowers.Count > 0 ? gpuPowers.Max(p => p.Value) : 0f);
            var total = cpuPower + gpuPower;
            if (total <= 0) total = snap.Powers.Max(p => p.Value);

            SetMetric(PowerValue, $"{total:F0}", null);
            PowerSpark.Push(total);
            PowerSub.Text = $"CPU {cpuPower:F0} W  /  GPU {gpuPower:F0} W";
        }
        else
        {
            SetMetric(PowerValue, "--", null);
            PowerSub.Text = snap.IsHardwareDriverReady ? "无功耗读数" : "需要 PawnIO 驱动";
        }

        UpdateStatusLine(snap.IsHardwareDriverReady);

        // 明细：只列有效读数，按传感器原始顺序显示，就地更新
        var tempRows = snap.Temperatures
            .Where(TemperatureFilters.IsRelevant)
            .Take(10)
            .Select(s => new SensorRow(s.Id, s.Name, s.HardwareName, $"{s.Value:F1} °C"))
            .ToList();
        SyncCollection(_tempItems, tempRows);
        TempEmptyText.Visibility = tempRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // 去掉逐核心功耗（管理员模式下十几路），取最大的 6 路，按原始顺序显示避免行来回跳
        var topPowers = snap.Powers
            .Select((p, index) => (p, index))
            .Where(x => x.p.Value > 0.1f && !x.p.Name.Contains("Core #", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.p.Value)
            .Take(6)
            .OrderBy(x => x.index)
            .Select(x => x.p);

        // 转动中的风扇：名称（可在风扇页改名）+ 转速 + 当前占空比
        var fanRows = spinning
            .Select(c => new SensorRow(
                c.Key,
                AppSettings.Current.FanName(c),
                c.HardwareName,
                c.ControlPercent is { } pct ? $"{c.Rpm!.Value:F0} RPM  {pct:F0}%" : $"{c.Rpm!.Value:F0} RPM"))
            .ToList();
        SyncCollection(_fanItems, fanRows);
        FanEmptyText.Visibility = channels.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var idle = channels.Where(c => !c.IsSpinning).Select(c => AppSettings.Current.FanName(c)).ToList();
        FanIdleText.Visibility = idle.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FanIdleText.Text = idle.Count > 0 ? $"0 RPM（没接风扇或已停转）：{string.Join("、", idle)}" : "";

        var powerRows = topPowers.Select(s => new SensorRow(s.Id, s.Name, s.HardwareName, $"{s.Value:F1} W")).ToList();
        SyncCollection(_powerItems, powerRows);
        PowerEmptyText.Visibility = powerRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void SetMetric(TextBlock value, string text, Color? color)
    {
        value.Text = text;
        if (color is { } c) value.Foreground = new SolidColorBrush(c);
        else value.ClearValue(TextBlock.ForegroundProperty);
    }

    /// <summary>正常温度用默认文字色，只有偏高时才着色。</summary>
    private static Color? TempColor(float t) => t switch
    {
        >= 82f => Hot,
        >= 70f => Warn,
        _ => null
    };

    private void UpdateStatusLine(bool driverReady)
    {
        SetStatus(DriverDot, DriverText, driverReady ? "正常" : "未安装", driverReady ? Good : Warn);

        var threshold = AppSettings.Current.ThermalThresholdCelsius;
        SetStatus(SafetyDot, SafetyText, _emergencyActive ? "已触发" : $"{threshold:F0}°C", _emergencyActive ? Hot : Good);

        var nodes = App.Bus.GetRegisteredNodes();
        var curveOn = nodes.FirstOrDefault(n => n.NodeId == "mod.fan.curve")?.StatusMessage.StartsWith("已启用") == true;
        SetStatus(CurveDot, CurveText, curveOn ? "开" : "关", curveOn ? Accent : Idle);

        var rgb = nodes.FirstOrDefault(n => n.NodeId == "mod.rgb.ite");
        var (rgbText, rgbColor) = rgb switch
        {
            null => ("—", Idle),
            { State: EcuNodeState.Faulted } => ("出错", Hot),
            { StatusMessage: var m } when m.Contains("未检测") => ("未连接", Idle),
            _ => ("已连接", Good)
        };
        SetStatus(RgbDot, RgbText, rgbText, rgbColor);
    }

    private static void SetStatus(Ellipse dot, TextBlock text, string value, Color color)
    {
        text.Text = value;
        if (dot.Fill is SolidColorBrush b && b.Color == color) return;
        dot.Fill = new SolidColorBrush(color);
    }

    private static string ShortGpuName(string name) =>
        name.Replace("(R)", "").Replace("(TM)", "").Replace("  ", " ").Trim();

    // ───────────────────────── PawnIO 安装 ─────────────────────────

    private async void InstallPawnIo_Click(object sender, RoutedEventArgs e)
    {
        InstallPawnIoBtn.IsEnabled = false;
        InstallPawnIoBtn.Content = "正在安装…";

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "winget",
                Arguments = "install --id namazso.PawnIO -e --accept-source-agreements --accept-package-agreements",
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 winget");
            await proc.WaitForExitAsync();

            // 按退出码与驱动实际状态判断，而不是无条件提示成功
            if (proc.ExitCode == 0 || HardwareMonitorNode.IsPawnIoInstalled())
            {
                App.Bus.Publish(BusArbitrationId.HardwareReinitialize, "ui.dashboard", null, BusPriority.High, "安装 PawnIO 后重载硬件传感器");
                ShowAction("PawnIO 已安装", "如果读数还是空的，重启一次 Vane。", InfoBarSeverity.Success);
            }
            else
            {
                ShowAction("PawnIO 安装失败", $"winget 返回 0x{proc.ExitCode:X8}。也可以在终端运行 winget install namazso.PawnIO。", InfoBarSeverity.Error);
            }
        }
        catch (Exception ex)
        {
            ShowAction("无法运行 winget", $"{ex.Message}。可以在终端运行 winget install namazso.PawnIO。", InfoBarSeverity.Error);
        }
        finally
        {
            InstallPawnIoBtn.IsEnabled = true;
            InstallPawnIoBtn.Content = "安装 PawnIO";
        }
    }

    private void ShowAction(string title, string message, InfoBarSeverity severity)
    {
        ActionInfoBar.Title = title;
        ActionInfoBar.Message = message;
        ActionInfoBar.Severity = severity;
        ActionInfoBar.IsOpen = true;
    }

    // ───────────────────────── 列表同步 ─────────────────────────

    private static void SyncCollection(ObservableCollection<ObservableSensorItem> target, IReadOnlyList<SensorRow> latest)
    {
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!latest.Any(x => x.Key == target[i].Key)) target.RemoveAt(i);
        }

        for (int i = 0; i < latest.Count; i++)
        {
            var row = latest[i];
            var existing = target.FirstOrDefault(x => x.Key == row.Key);
            if (existing is not null)
            {
                existing.ValueText = row.ValueText;
            }
            else
            {
                target.Insert(Math.Min(i, target.Count), new ObservableSensorItem(row.Key, row.Name, row.Hardware, row.ValueText));
            }
        }
    }

    private static SensorReading? PickByName(IReadOnlyList<SensorReading> candidates, params string[] preferredNames)
    {
        foreach (var name in preferredNames)
        {
            var hit = candidates.FirstOrDefault(c => c.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit;
        }
        return candidates.FirstOrDefault();
    }

    // ───────────────────────── 响应式布局 ─────────────────────────

    private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 900;
        if (_isNarrowLayout == narrow) return;
        _isNarrowLayout = narrow;

        Border[] kpis = [CpuCard, GpuCard, FanCard, PowerCard];
        for (int i = 0; i < kpis.Length; i++)
        {
            Grid.SetColumn(kpis[i], narrow ? (i % 2) * 2 : i);
            Grid.SetColumnSpan(kpis[i], narrow ? 2 : 1);
            Grid.SetRow(kpis[i], narrow ? i / 2 : 0);
        }

        // 明细三张卡：宽屏一行三列，窄屏上下堆叠
        Border[] details = [TempCard, FanListCard, PowerListCard];
        for (int i = 0; i < details.Length; i++)
        {
            Grid.SetColumn(details[i], narrow ? 0 : i);
            Grid.SetColumnSpan(details[i], narrow ? 3 : 1);
            Grid.SetRow(details[i], narrow ? i : 0);
        }

        // 窄屏时情景模式放到标题下方
        Grid.SetRow(QuickModes, narrow ? 1 : 0);
        Grid.SetColumn(QuickModes, narrow ? 0 : 1);
        QuickModes.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    // ───────────────────────── 情景模式 ─────────────────────────

    private void ApplyScenario(int index)
    {
        if (index < 0 || index >= Scenarios.Length) return;
        var (label, plan, fanPercent) = Scenarios[index];

        // 1. 切换 Windows 电源计划
        App.Bus.Publish(BusArbitrationId.PowerPlanSetCommand, "ui.dashboard", new PowerPlanSetPayload(plan), BusPriority.High, $"情景 {label}：电源计划");

        // 2. 关闭温控曲线后统一设置可控风扇
        App.Bus.Publish(BusArbitrationId.FanCurveUpdateCommand, "ui.dashboard", new FanCurveConfigPayload(false, []), BusPriority.High, $"情景 {label}：关闭曲线");
        foreach (var ctrl in _lastFanControls)
        {
            App.Bus.Publish(BusArbitrationId.FanSetPercentCommand, "ui.dashboard", new FanSetPercentPayload(ctrl.Id, fanPercent), BusPriority.High, $"{label}: {ctrl.Name} → {fanPercent:F0}%");
        }

        if (_lastFanControls.Count == 0)
        {
            ShowAction($"已切换到{label}", "电源计划已切换。没有检测到可控风扇，风扇仍由 BIOS 控制。", InfoBarSeverity.Informational);
        }
        else
        {
            ActionInfoBar.IsOpen = false;
        }
    }
}
