using System.Diagnostics;
using System.Reflection;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenGCC.App.Services;
using OpenGCC.Bus;

namespace OpenGCC.App.Views;

public sealed partial class SettingsPage : Page
{
    private static readonly (string Value, string Label, string Glyph)[] ThemeOptions =
    [
        (AppSettings.ThemeSystem, "跟随系统", ""),
        (AppSettings.ThemeLight,  "浅色",     ""),
        (AppSettings.ThemeDark,   "深色",     "")
    ];

    private readonly List<(Button Button, string Value)> _themeButtons = [];

    // 加载已保存值时会触发 SelectionChanged/ValueChanged，期间不要回写设置。
    // 必须初始为 true：InitializeComponent 期间滑块会把默认值 0 钳制到 Minimum(80) 并触发 ValueChanged，
    // 若此时不拦截，会把阈值静默改写成 80°C 并下发到过温保护节点。
    private bool _loading = true;

    public SettingsPage()
    {
        InitializeComponent();
        BuildThemeSegment();
        LoadFromSettings();

        _ = RefreshAutostartAsync();

        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"版本 {version?.ToString(3) ?? "--"}";
        ActualThemeChanged += (_, _) => RefreshThemeSegment();
    }

    private void BuildThemeSegment()
    {
        foreach (var (value, label, glyph) in ThemeOptions)
        {
            var button = new Button
            {
                Content = label,
                Padding = new Thickness(14, 5, 14, 5),
                MinWidth = 56,
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(0)
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"主题：{label}");
            button.Click += (_, _) => SetTheme(value);
            ThemeSegment.Children.Add(button);
            _themeButtons.Add((button, value));
        }
    }

    private void LoadFromSettings()
    {
        _loading = true;
        var s = AppSettings.Current;

        SelectByTag(BackdropCombo, s.Backdrop, fallbackIndex: 3);
        SelectByTag(StartPageCombo, s.StartPage, fallbackIndex: 0);
        CloseBehaviorCombo.SelectedIndex = s.CloseToTray ? 0 : 1;
        ThresholdSlider.Value = Math.Clamp(s.ThermalThresholdCelsius, 80f, 100f);
        ThresholdValueText.Text = $"{ThresholdSlider.Value:F0} °C";
        RefreshThemeSegment();

        _loading = false;
    }

    private static void SelectByTag(ComboBox combo, string tag, int fallbackIndex)
    {
        var index = combo.Items.OfType<ComboBoxItem>().ToList().FindIndex(i => (string)i.Tag == tag);
        combo.SelectedIndex = index >= 0 ? index : fallbackIndex;
    }

    private void RefreshThemeSegment()
    {
        foreach (var (button, value) in _themeButtons)
        {
            if (value == AppSettings.Current.Theme)
            {
                // 选中段：AccentButtonStyle，颜色由 Page.Resources 中的品牌橙覆写
                button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
                button.ClearValue(Control.BackgroundProperty);
            }
            else
            {
                button.Style = (Style)Application.Current.Resources["DefaultButtonStyle"];
                button.Background = new SolidColorBrush(Colors.Transparent);
            }
            button.BorderThickness = new Thickness(0);
        }
    }

    private void SetTheme(string theme)
    {
        if (AppSettings.Current.Theme == theme) return;
        AppSettings.Current.Theme = theme;
        AppSettings.Current.Save();
        App.MainWindowInstance?.ApplyAppearance();
        RefreshThemeSegment();
    }

    private void BackdropCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || BackdropCombo.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        AppSettings.Current.Backdrop = tag;
        AppSettings.Current.Save();
        App.MainWindowInstance?.ApplyAppearance();
    }

    private void StartPageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || StartPageCombo.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        AppSettings.Current.StartPage = tag;
        AppSettings.Current.Save();
    }

    private void CloseBehaviorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || CloseBehaviorCombo.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        AppSettings.Current.CloseToTray = tag == "tray";
        AppSettings.Current.Save();
    }

    // 自启动状态以计划任务是否存在为准（不存设置文件），查询 schtasks 需要一点时间，异步读取
    private bool _autostartBusy;

    private async Task RefreshAutostartAsync()
    {
        _autostartBusy = true;
        AutostartToggle.IsEnabled = false;
        var enabled = await StartupTask.IsEnabledAsync();
        AutostartToggle.IsOn = enabled;
        AutostartToggle.IsEnabled = true;
        _autostartBusy = false;
    }

    private async void AutostartToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_autostartBusy) return;
        _autostartBusy = true;
        AutostartToggle.IsEnabled = false;

        var wanted = AutostartToggle.IsOn;
        var error = wanted ? await StartupTask.EnableAsync() : await StartupTask.DisableAsync();

        // 错误直接显示在这一行的说明文字里（页面底部的 InfoBar 往往在可视区域之外，看不到）
        if (error is not null)
        {
            AutostartDesc.Text = $"{(wanted ? "开启" : "关闭")}失败：{error}";
            AutostartDesc.Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 239, 68, 68));
            AutostartDesc.Opacity = 1;
        }
        else
        {
            AutostartDesc.Text = "登录 Windows 后在后台启动，不显示窗口";
            AutostartDesc.ClearValue(TextBlock.ForegroundProperty);
            AutostartDesc.ClearValue(UIElement.OpacityProperty);
        }

        // 无论成功与否，都以计划任务的实际状态为准
        AutostartToggle.IsOn = await StartupTask.IsEnabledAsync();
        AutostartToggle.IsEnabled = true;
        _autostartBusy = false;
    }

    private void ThresholdSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (ThresholdValueText is null) return;
        ThresholdValueText.Text = $"{e.NewValue:F0} °C";
        if (_loading) return;

        var threshold = (float)e.NewValue;
        AppSettings.Current.ThermalThresholdCelsius = threshold;
        AppSettings.Current.Save();
        App.Bus.Publish(BusArbitrationId.ThermalThresholdSetCommand, "ui.settings", threshold, BusPriority.High, $"过温阈值 → {threshold:F0}°C");
    }

    private void OpenConfigFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.FolderPath);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppSettings.FolderPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowInfo("无法打开文件夹", ex.Message, InfoBarSeverity.Error);
        }
    }

    private void ResetSettings_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.ResetToDefaults();
        LoadFromSettings();
        App.MainWindowInstance?.ApplyAppearance();
        App.Bus.Publish(BusArbitrationId.ThermalThresholdSetCommand, "ui.settings", AppSettings.Current.ThermalThresholdCelsius, BusPriority.High, "恢复默认过温阈值");
        ShowInfo("已恢复默认设置", "", InfoBarSeverity.Success);
    }

    private void ShowInfo(string title, string message, InfoBarSeverity severity)
    {
        SettingsInfoBar.Title = title;
        SettingsInfoBar.Message = message;
        SettingsInfoBar.Severity = severity;
        SettingsInfoBar.IsOpen = true;
    }
}
