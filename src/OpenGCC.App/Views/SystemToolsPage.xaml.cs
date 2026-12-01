using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using OpenGCC.App.Services;
using OpenGCC.Bus;
using OpenGCC.Bus.Payloads;
using Windows.UI;

namespace OpenGCC.App.Views;

public sealed partial class SystemToolsPage : Page
{
    private static readonly Color Warn = ColorHelper.FromArgb(255, 245, 158, 11);

    private readonly List<IDisposable> _subs = [];
    private IReadOnlyList<GccServiceInfo> _lastServices = [];
    private IReadOnlyList<PowerPlanInfo> _plans = [];

    public SystemToolsPage()
    {
        InitializeComponent();
        PlanSelector.SelectionChanged += (_, i) =>
        {
            if (i < 0 || i >= _plans.Count) return;
            var plan = _plans[i];
            App.Bus.Publish(BusArbitrationId.PowerPlanSetCommand, "ui.system", new PowerPlanSetPayload(plan.SchemeGuid), BusPriority.High, $"切换电源计划 → {plan.Name}");
        };
        // 服务行的分隔线颜色依赖主题
        ActualThemeChanged += (_, _) => RenderServices(_lastServices);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        _subs.Add(App.Bus.Subscribe(BusArbitrationId.PowerPlanListReport, frame =>
        {
            if (frame.Payload is IReadOnlyList<PowerPlanInfo> plans)
            {
                DispatcherQueue.TryEnqueue(() => RenderPowerPlans(plans));
            }
            return Task.CompletedTask;
        }));

        _subs.Add(App.Bus.Subscribe(BusArbitrationId.GccServicesReport, frame =>
        {
            if (frame.Payload is IReadOnlyList<GccServiceInfo> services)
            {
                DispatcherQueue.TryEnqueue(() => RenderServices(services));
            }
            return Task.CompletedTask;
        }));

        _subs.Add(App.Bus.Subscribe(BusArbitrationId.NodeStatusChanged, frame =>
        {
            // 只提示失败；成功的结果在界面状态上已经能看到
            if (frame.SourceNodeId is "mod.system.maintenance" or "mod.system.power"
                && frame.Payload is NodeStatusPayload status
                && status.Message.Contains("失败"))
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    SystemInfoBar.Title = "操作失败";
                    SystemInfoBar.Message = status.Message;
                    SystemInfoBar.Severity = InfoBarSeverity.Error;
                    SystemInfoBar.IsOpen = true;
                });
            }
            return Task.CompletedTask;
        }));

        App.Bus.Publish(BusArbitrationId.PowerPlanRequestCommand, "ui.system", null, BusPriority.High, "读取电源计划");
        App.Bus.Publish(BusArbitrationId.GccServicesScanCommand, "ui.system", null, BusPriority.High, "扫描技嘉服务");
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        foreach (var s in _subs) s.Dispose();
        _subs.Clear();
        base.OnNavigatedFrom(e);
    }

    private void RenderPowerPlans(IReadOnlyList<PowerPlanInfo> plans)
    {
        var changed = _plans.Count != plans.Count || _plans.Zip(plans).Any(p => p.First.SchemeGuid != p.Second.SchemeGuid);
        _plans = plans;
        if (changed) PlanSelector.SetItems(plans.Select(p => ShortName(p.Name)).ToArray());

        var activeIndex = plans.ToList().FindIndex(p => p.IsActive);
        PlanSelector.SelectedIndex = activeIndex;
        PlanHint.Text = activeIndex < 0 ? "当前使用的是自定义计划" : "Windows 电源计划，切换后立即生效";
    }

    /// <summary>"平衡模式 (Balanced)" → "平衡模式"。</summary>
    private static string ShortName(string name)
    {
        var i = name.IndexOf(" (", StringComparison.Ordinal);
        return i > 0 ? name[..i] : name;
    }

    private void RenderServices(IReadOnlyList<GccServiceInfo> services)
    {
        _lastServices = services;
        ServicesPanel.Children.Clear();
        var running = services.Count(s => s.Status == "Running");
        StopAllBtn.IsEnabled = running > 0;

        ServiceHint.Text = services.Count == 0
            ? "没有找到技嘉的后台服务"
            : running == 0 ? $"{services.Count} 个，均已停止" : $"{services.Count} 个，{running} 个在运行";

        var easyTune = services.FirstOrDefault(s => s.ServiceName.Contains("EasyTune", StringComparison.OrdinalIgnoreCase));
        EasyTuneInfoBar.IsOpen = easyTune?.Status == "Running";
        StopEasyTuneBtn.IsEnabled = true;

        var divider = ThemeBrushes.Get(this, "GccTileStrokeBrush");
        for (int i = 0; i < services.Count; i++)
        {
            ServicesPanel.Children.Add(BuildServiceRow(services[i], divider, isFirst: i == 0));
        }
    }

    private static Border BuildServiceRow(GccServiceInfo svc, Brush divider, bool isFirst)
    {
        var isRunning = svc.Status == "Running";

        var row = new Grid { ColumnSpacing = 16 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var names = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock { Text = svc.DisplayName, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
        names.Children.Add(new TextBlock { Text = svc.ServiceName, FontSize = 11, Opacity = 0.45, FontFamily = new FontFamily("Consolas"), TextTrimming = TextTrimming.CharacterEllipsis });

        var state = new TextBlock { Text = isRunning ? "运行中" : "已停止", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        if (isRunning) state.Foreground = new SolidColorBrush(Warn); else state.Opacity = 0.5;

        var action = new Button { Content = isRunning ? "停止" : "启动", MinWidth = 64, VerticalAlignment = VerticalAlignment.Center };
        action.Click += (_, _) =>
        {
            // 服务操作在后台执行，完成后会重新扫描并重绘
            action.IsEnabled = false;
            action.Content = "…";
            App.Bus.Publish(
                BusArbitrationId.GccServiceActionCommand,
                "ui.system",
                new GccServiceActionPayload(svc.ServiceName, isRunning ? GccServiceAction.Stop : GccServiceAction.Start),
                BusPriority.High,
                $"{(isRunning ? "停止" : "启动")}服务 {svc.ServiceName}");
        };

        Grid.SetColumn(state, 1);
        Grid.SetColumn(action, 2);
        row.Children.Add(names);
        row.Children.Add(state);
        row.Children.Add(action);

        return new Border
        {
            Padding = new Thickness(0, 10, 0, 10),
            BorderBrush = divider,
            BorderThickness = new Thickness(0, isFirst ? 0 : 1, 0, 0),
            Child = row
        };
    }

    private void StopEasyTune_Click(object sender, RoutedEventArgs e)
    {
        var easyTune = _lastServices.FirstOrDefault(s => s.ServiceName.Contains("EasyTune", StringComparison.OrdinalIgnoreCase));
        if (easyTune is null) return;
        StopEasyTuneBtn.IsEnabled = false;
        App.Bus.Publish(BusArbitrationId.GccServiceActionCommand, "ui.system", new GccServiceActionPayload(easyTune.ServiceName, GccServiceAction.Stop), BusPriority.High, $"停止服务 {easyTune.ServiceName}");
    }

    private void StopAllServices_Click(object sender, RoutedEventArgs e)
    {
        StopAllBtn.IsEnabled = false;
        foreach (var svc in _lastServices.Where(s => s.Status == "Running"))
        {
            App.Bus.Publish(BusArbitrationId.GccServiceActionCommand, "ui.system", new GccServiceActionPayload(svc.ServiceName, GccServiceAction.Stop), BusPriority.High, $"批量停止 {svc.ServiceName}");
        }
    }

    private void RescanServices_Click(object sender, RoutedEventArgs e)
    {
        App.Bus.Publish(BusArbitrationId.GccServicesScanCommand, "ui.system", null, BusPriority.High, "重新扫描技嘉服务");
    }
}
