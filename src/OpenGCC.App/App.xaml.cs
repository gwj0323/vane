using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using OpenGCC.App.Services;
using OpenGCC.Bus;
using OpenGCC.Modules.Hardware;
using OpenGCC.Modules.Rgb;
using OpenGCC.Modules.System;

namespace OpenGCC.App;

public partial class App : Application
{
    private const string InstanceKey = "Vane.Main";

    public static IMessageBus Bus { get; private set; } = null!;
    public static MainWindow? MainWindowInstance { get; private set; }

    public App()
    {
        InitializeComponent();
        Bus = new CanMessageBus();
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        // 单实例：已有 Vane 在运行（例如开机自启后在托盘里）时，把这次启动转交给它然后退出。
        // 两个实例同时写风扇和 RGB 会互相打架，必须在启动硬件节点之前判断。
        var mainInstance = AppInstance.FindOrRegisterForKey(InstanceKey);
        if (!mainInstance.IsCurrent)
        {
            await mainInstance.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs());
            Exit();
            return;
        }
        mainInstance.Activated += OnRedirectedActivation;

        var startInBackground = Environment.GetCommandLineArgs()
            .Any(a => string.Equals(a, StartupTask.BackgroundArgument, StringComparison.OrdinalIgnoreCase));

        MainWindowInstance = new MainWindow();
        if (!startInBackground)
        {
            MainWindowInstance.Activate();
        }

        // 在后台异步挂载所有 ECU 节点，避免阻塞 UI 首屏渲染
        await Task.Run(async () =>
        {
            IBusNode[] nodes =
            [
                new SystemMaintenanceNode(),
                new PowerModeNode(),
                new RgbControllerNode(),
                new ThermalSafetyNode { EmergencyThresholdCelsius = AppSettings.Current.ThermalThresholdCelsius },
                new FanCurveControllerNode(),
                new HardwareMonitorNode(),
                new OpenGCC.Modules.Updates.UpdateNode()
            ];

            foreach (var node in nodes)
            {
                await Bus.RegisterAndStartNodeAsync(node);
            }
        });
    }

    /// <summary>另一个实例转交过来的启动：显示窗口（开机自启的后台启动除外）。</summary>
    private static void OnRedirectedActivation(object? sender, AppActivationArguments e)
    {
        if (e.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch
            && launch.Arguments?.Contains(StartupTask.BackgroundArgument, StringComparison.OrdinalIgnoreCase) == true)
        {
            return;
        }

        var window = MainWindowInstance;
        window?.DispatcherQueue.TryEnqueue(window.ShowFromTray);
    }
}
