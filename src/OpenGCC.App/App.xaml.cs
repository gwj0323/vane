using Microsoft.UI.Xaml;
using OpenGCC.Bus;
using OpenGCC.Modules.Hardware;
using OpenGCC.Modules.Rgb;
using OpenGCC.Modules.System;

namespace OpenGCC.App;

public partial class App : Application
{
    public static IMessageBus Bus { get; private set; } = null!;
    public static MainWindow? MainWindowInstance { get; private set; }

    public App()
    {
        InitializeComponent();
        Bus = new CanMessageBus();
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        MainWindowInstance = new MainWindow();
        MainWindowInstance.Activate();

        // 在后台异步挂载所有 ECU 节点，避免阻塞 UI 首屏渲染
        await Task.Run(async () =>
        {
            IBusNode[] nodes =
            [
                new SystemMaintenanceNode(),
                new PowerModeNode(),
                new RgbControllerNode(),
                new ThermalSafetyNode { EmergencyThresholdCelsius = Services.AppSettings.Current.ThermalThresholdCelsius },
                new FanCurveControllerNode(),
                new HardwareMonitorNode()
            ];

            foreach (var node in nodes)
            {
                await Bus.RegisterAndStartNodeAsync(node);
            }
        });
    }
}
