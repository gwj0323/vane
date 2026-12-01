using System.Collections.ObjectModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using OpenGCC.App.Controls;
using OpenGCC.App.Services;
using OpenGCC.Bus;
using OpenGCC.Bus.Payloads;
using OpenGCC.Modules.Hardware;
using Windows.Foundation;
using Windows.UI;

namespace OpenGCC.App.Views;

public sealed partial class FanControlPage : Page
{
    private enum FanMode { Bios, Quiet, Balanced, Full, Curve }

    private sealed record ModeInfo(FanMode Mode, string Label, float? Percent);

    private static readonly ModeInfo[] Modes =
    [
        new(FanMode.Bios,     "BIOS", null),
        new(FanMode.Quiet,    "35%",  35f),
        new(FanMode.Balanced, "55%",  55f),
        new(FanMode.Full,     "100%", 100f),
        new(FanMode.Curve,    "曲线", null)
    ];

    private static readonly FanCurvePoint[][] CurvePresetList = [
        [new(40, 20), new(55, 30), new(70, 45), new(82, 70), new(90, 100)],
        [new(35, 25), new(50, 40), new(65, 60), new(78, 80), new(88, 100)],
        [new(30, 35), new(45, 50), new(60, 70), new(72, 90), new(80, 100)]
    ];
    private static readonly FanCurvePoint[] StandardCurve = CurvePresetList[1];

    private static readonly Color Accent = ColorHelper.FromArgb(255, 255, 100, 0);
    private static readonly Color Good = ColorHelper.FromArgb(255, 16, 185, 129);
    private static readonly Color Warn = ColorHelper.FromArgb(255, 245, 158, 11);
    private static readonly Color Hot = ColorHelper.FromArgb(255, 239, 68, 68);
    private static readonly Color Sky = ColorHelper.FromArgb(255, 56, 189, 248);

    private const double PadLeft = 40, PadRight = 12, PadTop = 10, PadBottom = 26;
    private const float MinTemp = 20f, MaxTemp = 100f;

    private readonly List<IDisposable> _subs = [];
    private readonly ObservableCollection<UIElement> _channelCards = [];
    private readonly Dictionary<string, (Border Card, TextBlock Value, LevelBar Bar, Slider Slider)> _channels = new();
    private readonly List<FanCurvePoint> _curvePoints = [.. StandardCurve];

    private IReadOnlyList<SensorReading> _lastFanControls = [];
    private FanMode _mode = FanMode.Bios;
    private bool _modeInitialized;
    private bool _emergencyActive;
    private int _draggingIndex = -1;
    private float? _currentTempC;
    private bool? _isNarrowLayout;

    public FanControlPage()
    {
        InitializeComponent();
        ChannelRepeater.ItemsSource = _channelCards;

        ModeSelector.SetItems(Modes.Select(m => m.Label).ToArray());
        ModeSelector.SelectionChanged += (_, i) => ApplyMode(Modes[i].Mode);

        CurvePresetSelector.SetItems("安静", "标准", "激进");
        CurvePresetSelector.SelectedIndex = 1;
        CurvePresetSelector.SelectionChanged += (_, i) => ApplyCurvePreset(i);

        RefreshModeUi();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        // 首次进入时从曲线节点状态推断当前模式（页面被缓存，之后以本页记录为准）
        if (!_modeInitialized)
        {
            _modeInitialized = true;
            var curve = App.Bus.GetRegisteredNodes().FirstOrDefault(n => n.NodeId == "mod.fan.curve");
            if (curve?.StatusMessage.StartsWith("已启用") == true)
            {
                _mode = FanMode.Curve;
            }
            RefreshModeUi();
        }

        _subs.Add(App.Bus.Subscribe(BusArbitrationId.TelemetrySnapshot, frame =>
        {
            if (frame.Payload is TelemetrySnapshotPayload snap)
            {
                _lastFanControls = snap.FanControls;
                DispatcherQueue.TryEnqueue(() => OnTelemetry(snap));
            }
            return Task.CompletedTask;
        }));

        _subs.Add(App.Bus.SubscribeRange(BusArbitrationId.EmergencyThermalOverride, BusArbitrationId.EmergencyThermalRelease, frame =>
        {
            var active = frame.ArbitrationId == BusArbitrationId.EmergencyThermalOverride;
            DispatcherQueue.TryEnqueue(() =>
            {
                _emergencyActive = active;
                RefreshModeUi();
            });
            return Task.CompletedTask;
        }));

        App.Bus.Publish(BusArbitrationId.TelemetryRequestRefresh, "ui.fan", null, BusPriority.High, "刷新风扇列表");
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        foreach (var s in _subs) s.Dispose();
        _subs.Clear();
        base.OnNavigatedFrom(e);
    }

    // ───────────────────────── 遥测 ─────────────────────────

    private void OnTelemetry(TelemetrySnapshotPayload snap)
    {
        _currentTempC = TemperatureFilters.GetMaxRelevant(snap.Temperatures);

        MaxTempValue.Text = _currentTempC is { } t ? $"{t:F0}°C" : "--";
        // 正常温度用默认文字色，偏高才着色
        if (_currentTempC is >= 70f) MaxTempValue.Foreground = new SolidColorBrush(_currentTempC >= 82f ? Hot : Warn);
        else MaxTempValue.ClearValue(TextBlock.ForegroundProperty);

        CurveTargetValue.Text = _currentTempC is { } ct
            ? $"{FanCurveControllerNode.EvaluateCurve(_curvePoints, ct):F0}%"
            : "--";

        FanRpmValue.Text = snap.Fans.Count > 0 ? $"{snap.Fans.Max(f => f.Value):F0} RPM" : "--";
        FanRpmLabel.Text = snap.Fans.Count > 1 ? $"风扇（{snap.Fans.Count} 个中最高）" : "风扇";

        UpdateChannelCards(snap.FanControls);
        // 拖动中由 PointerMoved 负责重绘，避免遥测刷新打断交互
        if (_draggingIndex < 0) RedrawCurve();
    }

    // ───────────────────────── 控制模式 ─────────────────────────

    private void ApplyMode(FanMode mode)
    {
        _mode = mode;
        var info = Modes.First(m => m.Mode == mode);
        var count = _lastFanControls.Count;

        // 先下发曲线开关（关闭曲线必须在定速之前，否则曲线会立刻把转速改回去）
        App.Bus.Publish(BusArbitrationId.FanCurveUpdateCommand, "ui.fan",
            new FanCurveConfigPayload(mode == FanMode.Curve, _curvePoints.ToList()), BusPriority.High,
            mode == FanMode.Curve ? "启用温控曲线" : "停用温控曲线");

        if (mode == FanMode.Bios)
        {
            foreach (var c in _lastFanControls)
            {
                App.Bus.Publish(BusArbitrationId.FanSetAutoCommand, "ui.fan", new FanSetAutoPayload(c.Id), BusPriority.High, $"恢复 {c.Name} BIOS 自动");
            }
        }
        else if (info.Percent is { } pct)
        {
            foreach (var c in _lastFanControls)
            {
                App.Bus.Publish(BusArbitrationId.FanSetPercentCommand, "ui.fan", new FanSetPercentPayload(c.Id, pct), BusPriority.High, $"固定转速: {c.Name} → {pct:F0}%");
            }
            foreach (var ch in _channels.Values) ch.Slider.Value = pct;
        }

        RefreshModeUi();
        RedrawCurve();

        if (count == 0 && mode != FanMode.Curve)
        {
            ShowFeedback("没有可控风扇", "设置已保存，但现在不会作用到硬件。", InfoBarSeverity.Warning);
        }
        else
        {
            FanInfoBar.IsOpen = false;
        }
    }

    private void RefreshModeUi()
    {
        ModeSelector.SelectedIndex = Array.FindIndex(Modes, m => m.Mode == _mode);

        var info = Modes.First(m => m.Mode == _mode);
        ModeDesc.Text = _emergencyActive
            ? "温度过高，风扇已全速运行，降温后恢复"
            : _mode switch
            {
                FanMode.Bios => "由 BIOS 控制",
                FanMode.Curve => "按温控曲线调速",
                _ => $"固定在 {info.Percent:F0}%"
            };
        if (_emergencyActive) ModeDesc.Foreground = new SolidColorBrush(Hot);
        else ModeDesc.ClearValue(TextBlock.ForegroundProperty);

        CurveSummaryText.Text = _mode == FanMode.Curve ? "" : "未启用";
    }

    // ───────────────────────── 曲线绘制 ─────────────────────────

    private void CurveCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RedrawCurve();

    private (double W, double H) PlotSize() =>
        (CurveCanvas.ActualWidth - PadLeft - PadRight, CurveCanvas.ActualHeight - PadTop - PadBottom);

    private Point ToCanvas(float tempC, float percent)
    {
        var (w, h) = PlotSize();
        return new Point(
            PadLeft + w * ((Math.Clamp(tempC, MinTemp, MaxTemp) - MinTemp) / (MaxTemp - MinTemp)),
            PadTop + h * (1.0 - Math.Clamp(percent, 0, 100) / 100.0));
    }

    private void RedrawCurve()
    {
        var cw = CurveCanvas.ActualWidth;
        var ch = CurveCanvas.ActualHeight;
        if (cw < 120 || ch < 100) return;

        CurveCanvas.Children.Clear();
        var (plotW, plotH) = PlotSize();
        var curveActive = _mode == FanMode.Curve;
        var labelBrush = new SolidColorBrush(Color.FromArgb(0xB0, 0x8C, 0x8C, 0x8C));
        var gridBrush = new SolidColorBrush(Color.FromArgb(0x28, 0x80, 0x80, 0x80));

        // 网格与刻度
        for (int pct = 0; pct <= 100; pct += 25)
        {
            var y = PadTop + plotH * (1.0 - pct / 100.0);
            CurveCanvas.Children.Add(new Line { X1 = PadLeft, Y1 = y, X2 = cw - PadRight, Y2 = y, Stroke = gridBrush, StrokeThickness = 1 });
            AddLabel($"{pct}%", 0, y - 8, labelBrush);
        }
        for (int tick = 20; tick <= 100; tick += 20)
        {
            var x = PadLeft + plotW * ((tick - MinTemp) / (MaxTemp - MinTemp));
            CurveCanvas.Children.Add(new Line { X1 = x, Y1 = PadTop, X2 = x, Y2 = ch - PadBottom, Stroke = gridBrush, StrokeThickness = 1 });
            AddLabel($"{tick}°C", x - 15, ch - PadBottom + 6, labelBrush);
        }

        // 折线 + 很淡的填充；未启用时整体变灰
        var lineColor = curveActive ? Accent : Color.FromArgb(255, 0x8C, 0x8C, 0x8C);
        var fillPoly = new Polygon { Fill = new SolidColorBrush(Color.FromArgb(0x18, lineColor.R, lineColor.G, lineColor.B)) };
        var line = new Polyline
        {
            Stroke = new SolidColorBrush(lineColor),
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round
        };

        var first = ToCanvas(MinTemp, _curvePoints[0].FanPercent);
        var last = ToCanvas(MaxTemp, _curvePoints[^1].FanPercent);
        fillPoly.Points.Add(new Point(PadLeft, ch - PadBottom));
        fillPoly.Points.Add(first);
        line.Points.Add(first);
        foreach (var p in _curvePoints)
        {
            var cp = ToCanvas(p.TempC, p.FanPercent);
            fillPoly.Points.Add(cp);
            line.Points.Add(cp);
        }
        fillPoly.Points.Add(last);
        line.Points.Add(last);
        fillPoly.Points.Add(new Point(cw - PadRight, ch - PadBottom));
        CurveCanvas.Children.Add(fillPoly);
        CurveCanvas.Children.Add(line);

        // 当前温度参考线 + 工作点
        if (_currentTempC is { } temp)
        {
            var target = FanCurveControllerNode.EvaluateCurve(_curvePoints, temp);
            var op = ToCanvas(temp, target);
            CurveCanvas.Children.Add(new Line
            {
                X1 = op.X, Y1 = PadTop, X2 = op.X, Y2 = ch - PadBottom,
                Stroke = new SolidColorBrush(Color.FromArgb(0xB0, Good.R, Good.G, Good.B)),
                StrokeThickness = 1.5,
                StrokeDashArray = [4, 3]
            });
            var marker = new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(Good), IsHitTestVisible = false };
            Canvas.SetLeft(marker, op.X - 4);
            Canvas.SetTop(marker, op.Y - 4);
            CurveCanvas.Children.Add(marker);
        }

        // 控制点：可见圆点 + 更大的透明热区，便于抓取
        for (int i = 0; i < _curvePoints.Count; i++)
        {
            var idx = i;
            var cp = ToCanvas(_curvePoints[i].TempC, _curvePoints[i].FanPercent);
            var dragging = idx == _draggingIndex;
            var size = dragging ? 14 : 10;

            var dot = new Ellipse
            {
                Width = size,
                Height = size,
                Fill = new SolidColorBrush(lineColor),
                IsHitTestVisible = false
            };
            Canvas.SetLeft(dot, cp.X - size / 2.0);
            Canvas.SetTop(dot, cp.Y - size / 2.0);

            var hit = new Ellipse { Width = 32, Height = 32, Fill = new SolidColorBrush(Colors.Transparent) };
            Canvas.SetLeft(hit, cp.X - 16);
            Canvas.SetTop(hit, cp.Y - 16);
            ToolTipService.SetToolTip(hit, $"{_curvePoints[idx].TempC:F0}°C  {_curvePoints[idx].FanPercent:F0}%");

            // 指针捕获挂在常驻的 Canvas 上：重绘会清空圆点，捕获在圆点上会在第一次重绘时丢失
            hit.PointerPressed += (_, args) =>
            {
                _draggingIndex = idx;
                CurveCanvas.CapturePointer(args.Pointer);
                RedrawCurve();
                args.Handled = true;
            };

            CurveCanvas.Children.Add(dot);
            CurveCanvas.Children.Add(hit);

            if (dragging) AddBubble($"{_curvePoints[idx].TempC:F0}°C  {_curvePoints[idx].FanPercent:F0}%", cp, Accent);
        }
    }

    private void AddLabel(string text, double x, double y, Brush brush)
    {
        var tb = new TextBlock { Text = text, FontSize = 11, Foreground = brush, IsHitTestVisible = false };
        Canvas.SetLeft(tb, x);
        Canvas.SetTop(tb, y);
        CurveCanvas.Children.Add(tb);
    }

    /// <summary>在点的上方绘制一个小气泡标签；靠近右侧/顶部边缘时自动翻转位置。</summary>
    private void AddBubble(string text, Point anchor, Color color, bool preferBelow = false)
    {
        var bubble = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 3, 8, 3),
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x1B, 0x1E, 0x25)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x90, color.R, color.G, color.B)),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Child = new TextBlock { Text = text, FontSize = 11, Foreground = new SolidColorBrush(Colors.White), FontFamily = new FontFamily("Consolas") }
        };
        bubble.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var bw = bubble.DesiredSize.Width;
        var bh = bubble.DesiredSize.Height;

        var x = anchor.X + 12;
        if (x + bw > CurveCanvas.ActualWidth - 4) x = anchor.X - bw - 12;
        var above = anchor.Y - bh - 10;
        var below = anchor.Y + 14;
        var bottomLimit = CurveCanvas.ActualHeight - PadBottom - bh;
        var y = preferBelow
            ? (below <= bottomLimit ? below : above)
            : (above >= 0 ? above : below);

        Canvas.SetLeft(bubble, x);
        Canvas.SetTop(bubble, y);
        CurveCanvas.Children.Add(bubble);
    }

    // ───────────────────────── 曲线交互 ─────────────────────────

    private void CurveCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var idx = _draggingIndex;
        if (idx < 0 || idx >= _curvePoints.Count) return;

        var (plotW, plotH) = PlotSize();
        if (plotW <= 0 || plotH <= 0) return;

        var pos = e.GetCurrentPoint(CurveCanvas).Position;
        var temp = (float)(MinTemp + (pos.X - PadLeft) / plotW * (MaxTemp - MinTemp));
        var pct = (float)((1.0 - (pos.Y - PadTop) / plotH) * 100.0);

        // 温度与转速都限制在相邻控制点之间，保证曲线单调不减
        var minT = idx > 0 ? _curvePoints[idx - 1].TempC + 3f : MinTemp;
        var maxT = idx < _curvePoints.Count - 1 ? _curvePoints[idx + 1].TempC - 3f : MaxTemp;
        var minP = idx > 0 ? _curvePoints[idx - 1].FanPercent : 0f;
        var maxP = idx < _curvePoints.Count - 1 ? _curvePoints[idx + 1].FanPercent : 100f;

        _curvePoints[idx] = new FanCurvePoint(
            MathF.Round(Math.Clamp(temp, minT, maxT)),
            MathF.Round(Math.Clamp(pct, minP, maxP)));

        RedrawCurve();
        e.Handled = true;
    }

    private void CurveCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_draggingIndex < 0) return;
        CurveCanvas.ReleasePointerCapture(e.Pointer);
        EndDrag();
    }

    private void CurveCanvas_PointerCaptureLost(object sender, PointerRoutedEventArgs e) => EndDrag();

    private void EndDrag()
    {
        if (_draggingIndex < 0) return;
        _draggingIndex = -1;
        // 手动拖动后不再对应任何预设
        CurvePresetSelector.SelectedIndex = -1;
        PublishCurveConfig();
        RedrawCurve();
    }

    private void PublishCurveConfig()
    {
        var enabled = _mode == FanMode.Curve;
        App.Bus.Publish(BusArbitrationId.FanCurveUpdateCommand, "ui.fan",
            new FanCurveConfigPayload(enabled, _curvePoints.ToList()), BusPriority.High,
            enabled ? "更新温控曲线" : "保存温控曲线（未启用）");
    }

    private void ApplyCurvePreset(int index)
    {
        if (index < 0 || index >= CurvePresetList.Length) return;
        _curvePoints.Clear();
        _curvePoints.AddRange(CurvePresetList[index]);
        PublishCurveConfig();
        RedrawCurve();
    }

    // ───────────────────────── 独立通道 ─────────────────────────

    private void UpdateChannelCards(IReadOnlyList<SensorReading> controls)
    {
        EmptyHint.Visibility = controls.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ChannelCountText.Text = controls.Count > 0 ? $"{controls.Count} 个" : "";

        // 移除已消失的通道（硬件重载后控制 ID 可能变化）
        foreach (var staleId in _channels.Keys.Where(id => controls.All(c => c.Id != id)).ToList())
        {
            _channelCards.Remove(_channels[staleId].Card);
            _channels.Remove(staleId);
        }

        foreach (var ctrl in controls)
        {
            var isAuto = ctrl.Value < 0f;
            var valueText = isAuto ? "自动" : $"{ctrl.Value:F0}%";
            var barValue = isAuto ? 0.0 : Math.Clamp(ctrl.Value, 0, 100);

            if (_channels.TryGetValue(ctrl.Id, out var existing))
            {
                existing.Value.Text = valueText;
                existing.Bar.Value = barValue;
                continue;
            }

            _channels[ctrl.Id] = BuildChannelCard(ctrl, valueText, barValue, isAuto);
            _channelCards.Add(_channels[ctrl.Id].Card);
        }
    }

    private (Border Card, TextBlock Value, LevelBar Bar, Slider Slider) BuildChannelCard(SensorReading ctrl, string valueText, double barValue, bool isAuto)
    {
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var names = new StackPanel { Spacing = 1 };
        names.Children.Add(new TextBlock { Text = ctrl.Name, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        names.Children.Add(new TextBlock { Text = ctrl.HardwareName, FontSize = 11, Opacity = 0.5, TextTrimming = TextTrimming.CharacterEllipsis });

        var value = new TextBlock
        {
            Text = valueText,
            FontSize = 18,
            FontFamily = new FontFamily("Consolas"),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(value, 1);
        header.Children.Add(names);
        header.Children.Add(value);

        var bar = new LevelBar { Height = 4, Value = barValue, Fill = new SolidColorBrush(Sky) };

        var sliderRow = new Grid { ColumnSpacing = 10 };
        sliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        var slider = new Slider { Minimum = 0, Maximum = 100, StepFrequency = 5, Value = isAuto ? 50 : Math.Clamp(ctrl.Value, 0, 100) };
        var sliderValue = new TextBlock { Text = $"{slider.Value:F0}%", FontFamily = new FontFamily("Consolas"), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Opacity = 0.8 };
        slider.ValueChanged += (_, e) => sliderValue.Text = $"{e.NewValue:F0}%";
        Grid.SetColumn(sliderValue, 1);
        sliderRow.Children.Add(slider);
        sliderRow.Children.Add(sliderValue);

        var apply = new Button { Content = "应用", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        apply.Click += (_, _) =>
        {
            // 手动定速会退出曲线模式
            if (_mode == FanMode.Curve)
            {
                _mode = FanMode.Balanced;
                App.Bus.Publish(BusArbitrationId.FanCurveUpdateCommand, "ui.fan", new FanCurveConfigPayload(false, _curvePoints.ToList()), BusPriority.High, "手动定速，停用曲线");
            }
            App.Bus.Publish(BusArbitrationId.FanSetPercentCommand, "ui.fan", new FanSetPercentPayload(ctrl.Id, (float)slider.Value), BusPriority.High, $"手动定速 {ctrl.Name} → {slider.Value:F0}%");
            RefreshModeUi();
        };

        var auto = new Button { Content = "交给 BIOS" };
        auto.Click += (_, _) =>
            App.Bus.Publish(BusArbitrationId.FanSetAutoCommand, "ui.fan", new FanSetAutoPayload(ctrl.Id), BusPriority.High, $"恢复 {ctrl.Name} BIOS 自动");

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(apply);
        actions.Children.Add(auto);

        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(header);
        body.Children.Add(bar);
        body.Children.Add(sliderRow);
        body.Children.Add(actions);

        var card = new Border { Style = (Style)Application.Current.Resources["GccCardStyle"], Child = body };
        return (card, value, bar, slider);
    }

    private void ShowFeedback(string title, string message, InfoBarSeverity severity)
    {
        FanInfoBar.Title = title;
        FanInfoBar.Message = message;
        FanInfoBar.Severity = severity;
        FanInfoBar.IsOpen = true;
    }

    // ───────────────────────── 响应式布局 ─────────────────────────

    private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 820;
        if (_isNarrowLayout == narrow) return;
        _isNarrowLayout = narrow;

        // 窄屏时模式选择放到标题下方
        Grid.SetRow(ModeSelector, narrow ? 1 : 0);
        Grid.SetColumn(ModeSelector, narrow ? 0 : 1);
        ModeSelector.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }
}
