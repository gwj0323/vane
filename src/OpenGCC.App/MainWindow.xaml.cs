using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenGCC.App.Services;
using OpenGCC.App.Views;
using OpenGCC.Bus;
using OpenGCC.Bus.Payloads;
using Windows.Graphics;

namespace OpenGCC.App;

public sealed partial class MainWindow : Window
{
    private readonly IDisposable _sysInfoSub;
    private readonly TrayIcon? _tray;
    private bool _exitRequested;

    public MainWindow()
    {
        InitializeComponent();

        // 自定义无边框沉浸式标题栏 + Mica 材质
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        // 与 48px 自定义标题栏高度对齐，避免系统按钮比标题栏矮一截
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;

        // 窗口图标（任务栏 / Alt+Tab）；exe 内嵌图标只影响资源管理器，运行中的窗口需单独设置
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
        }

        // 主题 / 材质来自用户设置；"跟随系统"时系统切换主题也要同步标题栏按钮颜色
        RootGrid.ActualThemeChanged += (_, _) => ApplyTitleBarColors();
        ApplyAppearance();

        // 设置舒适的默认窗口尺寸
        AppWindow.Resize(new SizeInt32(1260, 820));

        _sysInfoSub = App.Bus.Subscribe(BusArbitrationId.SystemInfoReport, frame =>
        {
            if (frame.Payload is SystemInfoPayload info)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    TitleBoardBadge.Text = $"·  {info.MotherboardProduct}  (BIOS {info.BiosVersion})";
                });
            }
            return Task.CompletedTask;
        });

        // 启动页面按设置选择（找不到对应项时回到总览）
        var startTag = AppSettings.Current.StartPage;
        var startItem = NavView.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == startTag)
                        ?? (NavigationViewItem)NavView.MenuItems[0];
        NavView.SelectedItem = startItem;
        var startPage = ResolvePage((string)startItem.Tag);
        if (ContentFrame.CurrentSourcePageType != startPage)
        {
            ContentFrame.Navigate(startPage);
        }

        // 托盘图标常驻：窗口关闭后（或开机后台启动时）从这里打开 / 退出
        if (File.Exists(iconPath))
        {
            _tray = new TrayIcon(WinRT.Interop.WindowNative.GetWindowHandle(this), iconPath, "Vane 风翎");
            _tray.OpenRequested += ShowFromTray;
            _tray.ExitRequested += ExitApp;
        }

        AppWindow.Closing += AppWindow_Closing;
        Closed += MainWindow_Closed;
    }

    /// <summary>点关闭按钮时：按设置缩到托盘继续运行，或者真正退出。</summary>
    private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_exitRequested || !AppSettings.Current.CloseToTray || _tray is null) return;

        args.Cancel = true;
        AppWindow.Hide();

        if (!AppSettings.Current.TrayHintShown)
        {
            AppSettings.Current.TrayHintShown = true;
            AppSettings.Current.Save();
            _tray.ShowBalloon("Vane 仍在后台运行", "风扇设置和过温保护继续生效。右键托盘图标可以退出。");
        }
    }

    /// <summary>从托盘或第二次启动时显示窗口。</summary>
    public void ShowFromTray()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }
        AppWindow.Show();
        Activate();
    }

    /// <summary>真正退出：停止所有模块（风扇交还 BIOS）并关闭进程。</summary>
    public void ExitApp()
    {
        _exitRequested = true;
        Close();
    }

    /// <summary>应用主题与窗口材质（设置页修改后也调用此方法即时生效）。</summary>
    public void ApplyAppearance()
    {
        var settings = AppSettings.Current;

        RootGrid.RequestedTheme = settings.Theme switch
        {
            AppSettings.ThemeLight => ElementTheme.Light,
            AppSettings.ThemeDark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        SystemBackdrop = settings.Backdrop switch
        {
            AppSettings.BackdropMica => new MicaBackdrop { Kind = MicaKind.Base },
            AppSettings.BackdropAcrylic => new DesktopAcrylicBackdrop(),
            AppSettings.BackdropNone => null,
            _ => new MicaBackdrop { Kind = MicaKind.BaseAlt }
        };

        ApplyTitleBarColors();
    }

    /// <summary>
    /// 标题栏扩展到内容区后，系统按钮默认按"系统主题"着色；应用主题与系统不一致时
    /// （如系统浅色、应用深色）按钮会变成深色背景上的深色图标，这里按应用实际主题重设。
    /// </summary>
    private void ApplyTitleBarColors()
    {
        var dark = RootGrid.ActualTheme == ElementTheme.Dark;

        // 纯色背景模式下显示设计底色层；云母/亚克力材质时隐藏，让系统材质透出来
        BackgroundLayer.Visibility = AppSettings.Current.Backdrop == AppSettings.BackdropNone
            ? Visibility.Visible
            : Visibility.Collapsed;

        var tb = AppWindow.TitleBar;
        var fg = dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        tb.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        tb.ButtonForegroundColor = fg;
        tb.ButtonHoverForegroundColor = fg;
        tb.ButtonPressedForegroundColor = fg;
        tb.ButtonInactiveForegroundColor = dark
            ? Windows.UI.Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)
            : Windows.UI.Color.FromArgb(0x80, 0x00, 0x00, 0x00);
        tb.ButtonHoverBackgroundColor = dark
            ? Windows.UI.Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)
            : Windows.UI.Color.FromArgb(0x12, 0x00, 0x00, 0x00);
        tb.ButtonPressedBackgroundColor = dark
            ? Windows.UI.Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF)
            : Windows.UI.Color.FromArgb(0x0A, 0x00, 0x00, 0x00);
    }

    private static Type ResolvePage(string tag) => tag switch
    {
        "fan"      => typeof(FanControlPage),
        "rgb"      => typeof(RgbControlPage),
        "system"   => typeof(SystemToolsPage),
        "bus"      => typeof(BusMonitorPage),
        "updates"  => typeof(UpdatesPage),
        "settings" => typeof(SettingsPage),
        _          => typeof(DashboardPage)
    };

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _tray?.Dispose();
        _sysInfoSub.Dispose();

        // 必须同步等待节点停止：async void 会让进程在风扇交还 BIOS 之前就退出。
        // 放到线程池执行，避免在 UI 线程上同步等待造成死锁；最多等 5 秒。
        try
        {
            Task.Run(async () => await App.Bus.DisposeAsync()).Wait(TimeSpan.FromSeconds(5));
        }
        catch
        {
            // 退出路径上不再抛出
        }
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is not string tag) return;

        var pageType = ResolvePage(tag);
        if (ContentFrame.CurrentSourcePageType != pageType)
        {
            ContentFrame.Navigate(pageType);
        }
    }
}
