using System.Diagnostics;
using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using OpenGCC.App.Services;
using OpenGCC.Bus;
using OpenGCC.Bus.Payloads;
using Windows.System;
using Windows.UI;

namespace OpenGCC.App.Views;

public sealed partial class RgbControlPage : Page
{
    private sealed record ModeInfo(RgbEffectMode Mode, string Name);

    private static readonly ModeInfo[] Modes =
    [
        new(RgbEffectMode.Static,     "常亮"),
        new(RgbEffectMode.Pulse,      "呼吸"),
        new(RgbEffectMode.Flash,      "闪烁"),
        new(RgbEffectMode.ColorCycle, "循环"),
        new(RgbEffectMode.Off,        "关闭")
    ];

    private static readonly string[] Swatches =
    [
        "#FF6400", "#00B4FF", "#9333EA", "#EC4899", "#10B981", "#EF4444", "#FFF1D6", "#FFFFFF"
    ];

    private const int LedCount = 24;
    private static readonly Color LedOffColor = Color.FromArgb(255, 42, 45, 52);

    private readonly List<IDisposable> _subs = [];
    private readonly List<(Button Button, Ellipse Ring, Color Color)> _swatchButtons = [];
    private readonly SolidColorBrush[] _ledCore = new SolidColorBrush[LedCount];
    private readonly SolidColorBrush[] _ledHalo = new SolidColorBrush[LedCount];
    private readonly DispatcherTimer _animTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private RgbEffectMode _mode = RgbEffectMode.Static;
    private bool? _isNarrowLayout;

    public RgbControlPage()
    {
        InitializeComponent();
        BuildLedStrip();
        BuildSwatches();
        ModeSelector.SetItems(Modes.Select(m => m.Name).ToArray());
        ModeSelector.SelectionChanged += (_, i) => SelectMode(Modes[i].Mode);
        _animTimer.Tick += (_, _) => RenderPreviewFrame();
        LoadCalibration();
        RefreshAll();
    }

    // ───────────────────────── 颜色校准 ─────────────────────────

    private static readonly (RgbChannelOrder Order, string Name)[] ChannelOrders =
    [
        (RgbChannelOrder.Rgb, "RGB（标准）"),
        (RgbChannelOrder.Grb, "GRB"),
        (RgbChannelOrder.Brg, "BRG"),
        (RgbChannelOrder.Rbg, "RBG"),
        (RgbChannelOrder.Gbr, "GBR"),
        (RgbChannelOrder.Bgr, "BGR")
    ];

    private bool _loadingCalibration;

    private void LoadCalibration()
    {
        _loadingCalibration = true;
        ChannelOrderCombo.ItemsSource = ChannelOrders.Select(o => o.Name).ToList();
        ChannelOrderCombo.SelectedIndex = Math.Max(0, Array.FindIndex(ChannelOrders, o => o.Order == AppSettings.Current.RgbOrder));
        GammaToggle.IsOn = AppSettings.Current.RgbGammaCorrect;
        _loadingCalibration = false;
    }

    private void ChannelOrderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingCalibration || ChannelOrderCombo.SelectedIndex < 0) return;
        AppSettings.Current.RgbChannelOrder = ChannelOrders[ChannelOrderCombo.SelectedIndex].Order.ToString();
        AppSettings.Current.Save();
        ResendIfConnected();
    }

    private void GammaToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loadingCalibration) return;
        AppSettings.Current.RgbGammaCorrect = GammaToggle.IsOn;
        AppSettings.Current.Save();
        ResendIfConnected();
    }

    /// <summary>改了校准后立即重发当前效果，方便对照。</summary>
    private void ResendIfConnected()
    {
        if (DeviceCombo.SelectedItem is RgbDeviceInfo) SendRgbCommand(_mode);
    }

    private void TestRed_Click(object sender, RoutedEventArgs e) => SendTestColor(Color.FromArgb(255, 255, 0, 0));
    private void TestGreen_Click(object sender, RoutedEventArgs e) => SendTestColor(Color.FromArgb(255, 0, 255, 0));
    private void TestBlue_Click(object sender, RoutedEventArgs e) => SendTestColor(Color.FromArgb(255, 0, 0, 255));
    private void TestWhite_Click(object sender, RoutedEventArgs e) => SendTestColor(Color.FromArgb(255, 255, 255, 255));

    private void SendTestColor(Color color)
    {
        RgbColorPicker.Color = color;
        _mode = RgbEffectMode.Static;
        RefreshAll();
        SendRgbCommand(_mode);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        _subs.Add(App.Bus.Subscribe(BusArbitrationId.RgbDevicesReport, frame =>
        {
            if (frame.Payload is IReadOnlyList<RgbDeviceInfo> devices)
            {
                DispatcherQueue.TryEnqueue(() => ApplyDeviceList(devices));
            }
            return Task.CompletedTask;
        }));

        _subs.Add(App.Bus.Subscribe(BusArbitrationId.NodeStatusChanged, frame =>
        {
            if (frame.SourceNodeId == "mod.rgb.ite" && frame.Payload is NodeStatusPayload status)
            {
                DispatcherQueue.TryEnqueue(() => ShowStatus(status.Message, status.State == EcuNodeState.Faulted));
            }
            return Task.CompletedTask;
        }));

        App.Bus.Publish(BusArbitrationId.RgbRequestScanCommand, "ui.rgb", null, BusPriority.High, "扫描 RGB 控制器");
        _animTimer.Start();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _animTimer.Stop();
        foreach (var s in _subs) s.Dispose();
        _subs.Clear();
        base.OnNavigatedFrom(e);
    }

    // ───────────────────────── 构建界面 ─────────────────────────

    private void BuildLedStrip()
    {
        for (int i = 0; i < LedCount; i++)
        {
            LedStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _ledHalo[i] = new SolidColorBrush(Colors.Transparent);
            _ledCore[i] = new SolidColorBrush(LedOffColor);

            var cell = new Grid();
            cell.Children.Add(new Ellipse { Width = 26, Height = 26, Fill = _ledHalo[i] });
            cell.Children.Add(new Ellipse { Width = 11, Height = 11, Fill = _ledCore[i] });
            Grid.SetColumn(cell, i);
            LedStrip.Children.Add(cell);
        }
    }

    private void BuildSwatches()
    {
        foreach (var hex in Swatches)
        {
            var color = ParseHex(hex)!.Value;
            var ring = new Ellipse { Width = 34, Height = 34, StrokeThickness = 2, Stroke = new SolidColorBrush(Colors.Transparent) };
            var dot = new Ellipse
            {
                Width = 26,
                Height = 26,
                Fill = new SolidColorBrush(color),
                Stroke = new SolidColorBrush(Color.FromArgb(0x33, 0, 0, 0)),
                StrokeThickness = 1
            };

            var content = new Grid();
            content.Children.Add(ring);
            content.Children.Add(dot);

            var button = new Button
            {
                Width = 36,
                Height = 36,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(18),
                BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
                Content = content
            };
            ToolTipService.SetToolTip(button, hex);
            button.Click += (_, _) => OnSwatchClicked(color);

            SwatchPanel.Children.Add(button);
            _swatchButtons.Add((button, ring, color));
        }
    }

    // ───────────────────────── 交互 ─────────────────────────

    private void SelectMode(RgbEffectMode mode)
    {
        _mode = mode;
        RefreshAll();
    }

    private void OnSwatchClicked(Color color)
    {
        RgbColorPicker.Color = color;
        // 关灯 / 幻彩循环下选颜色没有意义，自动切回常亮
        if (_mode is RgbEffectMode.Off or RgbEffectMode.ColorCycle) _mode = RgbEffectMode.Static;
        RefreshAll();
        if (DeviceCombo.SelectedItem is RgbDeviceInfo)
        {
            SendRgbCommand(_mode);
        }
    }

    private void RgbColorPicker_ColorChanged(Microsoft.UI.Xaml.Controls.Primitives.ColorSpectrum sender, ColorChangedEventArgs args)
    {
        if (HexBox.FocusState == FocusState.Unfocused)
        {
            HexBox.Text = ToHex(args.NewColor);
        }
        RefreshAll();
    }

    private void Param_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e) => RefreshAll();

    private void HexBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            CommitHexInput();
            e.Handled = true;
        }
    }

    private void HexBox_LostFocus(object sender, RoutedEventArgs e) => CommitHexInput();

    private void CommitHexInput()
    {
        var text = HexBox.Text.Trim();
        if (!text.StartsWith('#')) text = "#" + text;

        if (ParseHex(text) is { } color)
        {
            RgbColorPicker.Color = color;
        }
        HexBox.Text = ToHex(RgbColorPicker.Color);
    }

    private void Rescan_Click(object sender, RoutedEventArgs e)
    {
        StatusChipText.Text = "正在查找…";
        App.Bus.Publish(BusArbitrationId.RgbRequestScanCommand, "ui.rgb", null, BusPriority.High, "重新扫描 RGB 控制器");
    }

    private void ApplyRgb_Click(object sender, RoutedEventArgs e) => SendRgbCommand(_mode);

    private void TurnOffRgb_Click(object sender, RoutedEventArgs e)
    {
        SelectMode(RgbEffectMode.Off);
        SendRgbCommand(RgbEffectMode.Off);
    }

    private void SendRgbCommand(RgbEffectMode mode)
    {
        if (DeviceCombo.SelectedItem is not RgbDeviceInfo device)
        {
            ShowStatus("没有选择控制器", isError: true);
            return;
        }

        var color = RgbColorPicker.Color;
        var payload = new RgbApplyEffectPayload(
            device.DevicePath,
            mode,
            color.R,
            color.G,
            color.B,
            (byte)BrightnessSlider.Value,
            (byte)SpeedSlider.Value,
            AppSettings.Current.RgbOrder,
            AppSettings.Current.RgbGammaCorrect);

        App.Bus.Publish(BusArbitrationId.RgbApplyEffectCommand, "ui.rgb", payload, BusPriority.High, $"应用灯效 {mode} {ToHex(color)}");
        ShowStatus("发送中…", isError: false);
    }

    private void ApplyDeviceList(IReadOnlyList<RgbDeviceInfo> devices)
    {
        // 重新扫描时保留用户已选的控制器
        var previousPath = (DeviceCombo.SelectedItem as RgbDeviceInfo)?.DevicePath;
        DeviceCombo.ItemsSource = devices;

        if (devices.Count > 0)
        {
            var keep = devices.ToList().FindIndex(d => d.DevicePath == previousPath);
            DeviceCombo.SelectedIndex = keep >= 0 ? keep : 0;
            StatusDot.Fill = new SolidColorBrush(ColorHelper.FromArgb(255, 16, 185, 129));
            StatusChipText.Text = devices.Count > 1 ? $"找到 {devices.Count} 个控制器" : "控制器已连接";
        }
        else
        {
            StatusDot.Fill = new SolidColorBrush(ColorHelper.FromArgb(255, 239, 68, 68));
            StatusChipText.Text = "没有找到控制器";
        }
    }

    private void ShowStatus(string message, bool isError)
    {
        StatusText.Text = message;
        // 非错误时清除前景色以继承当前主题（不能取 Application 级主题画刷，切深色后会错色）
        if (isError) StatusText.Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 239, 68, 68));
        else StatusText.ClearValue(TextBlock.ForegroundProperty);
    }

    // ───────────────────────── 状态刷新 ─────────────────────────

    private void RefreshAll()
    {
        // InitializeComponent 期间滑块/色环会提前触发事件，此时控件与灯珠尚未全部就绪
        if (_ledCore[0] is null) return;

        var info = Modes.First(m => m.Mode == _mode);
        var accent = (Brush)Application.Current.Resources["BrandAccentBrush"];
        ModeSelector.SelectedIndex = Array.FindIndex(Modes, m => m.Mode == _mode);

        var color = RgbColorPicker.Color;
        foreach (var (_, ring, swatchColor) in _swatchButtons)
        {
            var selected = swatchColor.R == color.R && swatchColor.G == color.G && swatchColor.B == color.B;
            ring.Stroke = selected ? accent : new SolidColorBrush(Colors.Transparent);
        }

        // 颜色在幻彩循环 / 关闭模式下无效：淡化并禁用颜色卡片
        var colorUsable = _mode is not (RgbEffectMode.ColorCycle or RgbEffectMode.Off);
        ColorCard.Opacity = colorUsable ? 1.0 : 0.45;
        ColorCard.IsHitTestVisible = colorUsable;
        ColorHintText.Text = _mode == RgbEffectMode.ColorCycle ? "循环模式下颜色自动变化" : "";
        ColorHintText.Visibility = _mode == RgbEffectMode.ColorCycle ? Visibility.Visible : Visibility.Collapsed;

        var animated = _mode is RgbEffectMode.Pulse or RgbEffectMode.Flash or RgbEffectMode.ColorCycle;
        SpeedSlider.IsEnabled = animated;
        BrightnessSlider.IsEnabled = _mode != RgbEffectMode.Off;

        BrightnessValueText.Text = $"{BrightnessSlider.Value:F0}%";
        SpeedValueText.Text = $"{SpeedSlider.Value:F0}";

        PreviewTitle.Text = info.Name;
        PreviewHexText.Text = _mode is RgbEffectMode.ColorCycle or RgbEffectMode.Off ? "" : ToHex(color);
        PreviewMetaText.Text = _mode == RgbEffectMode.Off
            ? ""
            : animated
                ? $"亮度 {BrightnessSlider.Value:F0}%  速度 {SpeedSlider.Value:F0}"
                : $"亮度 {BrightnessSlider.Value:F0}%";

        RenderPreviewFrame();
    }

    /// <summary>按当前模式绘制一帧 LED 灯带（DispatcherTimer 约 30fps 驱动）。</summary>
    private void RenderPreviewFrame()
    {
        if (_ledCore[0] is null) return;

        var t = _clock.Elapsed.TotalSeconds;
        var brightness = BrightnessSlider.Value / 100.0;
        // 速度 1..100 → 周期 4.0s..0.6s
        var period = 4.0 - (SpeedSlider.Value - 1) / 99.0 * 3.4;
        var baseColor = RgbColorPicker.Color;

        double level = _mode switch
        {
            RgbEffectMode.Pulse => 0.12 + 0.88 * (0.5 + 0.5 * Math.Sin(2 * Math.PI * t / period)),
            RgbEffectMode.Flash => (t % period) < period * 0.18 ? 1.0 : 0.06,
            RgbEffectMode.Off => 0,
            _ => 1.0
        };

        for (int i = 0; i < LedCount; i++)
        {
            Color c;
            if (_mode == RgbEffectMode.Off)
            {
                _ledCore[i].Color = LedOffColor;
                _ledHalo[i].Color = Colors.Transparent;
                continue;
            }

            if (_mode == RgbEffectMode.ColorCycle)
            {
                var hue = (t / period * 360.0 + i * 360.0 / LedCount) % 360.0;
                c = FromHsv(hue, 1.0, 1.0);
            }
            else
            {
                c = baseColor;
            }

            var intensity = brightness * level;
            // 灯珠熄灭时显示为暗灰色而非纯黑，点亮时向目标色过渡
            _ledCore[i].Color = Blend(LedOffColor, c, intensity);
            _ledHalo[i].Color = Color.FromArgb((byte)(55 * intensity), c.R, c.G, c.B);
        }
    }

    // ───────────────────────── 响应式布局 ─────────────────────────

    private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 820;
        if (_isNarrowLayout == narrow) return;
        _isNarrowLayout = narrow;

        Grid.SetColumn(ColorCard, 0);
        Grid.SetColumnSpan(ColorCard, narrow ? 2 : 1);
        Grid.SetColumn(ParamCard, narrow ? 0 : 1);
        Grid.SetColumnSpan(ParamCard, narrow ? 2 : 1);
        Grid.SetRow(ParamCard, narrow ? 1 : 0);
    }

    // ───────────────────────── 颜色工具 ─────────────────────────

    private static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static Color? ParseHex(string hex)
    {
        if (hex.Length != 7 || hex[0] != '#') return null;
        return uint.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)
            ? Color.FromArgb(255, (byte)(v >> 16), (byte)(v >> 8), (byte)v)
            : null;
    }

    private static Color Blend(Color from, Color to, double f)
    {
        f = Math.Clamp(f, 0, 1);
        return Color.FromArgb(255,
            (byte)(from.R + (to.R - from.R) * f),
            (byte)(from.G + (to.G - from.G) * f),
            (byte)(from.B + (to.B - from.B) * f));
    }

    private static Color FromHsv(double h, double s, double v)
    {
        var c = v * s;
        var x = c * (1 - Math.Abs(h / 60.0 % 2 - 1));
        var m = v - c;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };
        return Color.FromArgb(255, (byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }
}
