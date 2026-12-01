using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using OpenGCC.Bus;
using OpenGCC.Bus.Payloads;
using OpenGCC.Modules.Updates;

namespace OpenGCC.App.Views;

/// <summary>
/// 更新页：只负责展示。检查由更新模块（mod.updates）在总线上完成——
/// 这里发送请求帧、订阅报告帧，与其他功能模块的通信方式一致。
/// </summary>
public sealed partial class UpdatesPage : Page
{
    private readonly List<IDisposable> _subs = [];
    private string? _boardModel;
    private string? _releaseUrl;
    private bool _installedRequested;

    public UpdatesPage()
    {
        InitializeComponent();
        AppStatusText.Text = $"当前版本 {UpdateChecks.CurrentVersion}";
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        _subs.Add(App.Bus.Subscribe(BusArbitrationId.SystemInfoReport, frame =>
        {
            if (frame.Payload is SystemInfoPayload info) DispatcherQueue.TryEnqueue(() => ShowBios(info));
            return Task.CompletedTask;
        }));

        _subs.Add(App.Bus.Subscribe(BusArbitrationId.AppUpdateReport, frame =>
        {
            if (frame.Payload is AppUpdateInfo info) DispatcherQueue.TryEnqueue(() => ShowAppResult(info));
            return Task.CompletedTask;
        }));

        _subs.Add(App.Bus.Subscribe(BusArbitrationId.DriverUpdatesReport, frame =>
        {
            if (frame.Payload is DriverUpdatesResult result) DispatcherQueue.TryEnqueue(() => ShowDriverResult(result));
            return Task.CompletedTask;
        }));

        _subs.Add(App.Bus.Subscribe(BusArbitrationId.InstalledDriversReport, frame =>
        {
            if (frame.Payload is IReadOnlyList<InstalledDriverInfo> drivers) DispatcherQueue.TryEnqueue(() => InstalledList.ItemsSource = drivers);
            return Task.CompletedTask;
        }));

        App.Bus.Publish(BusArbitrationId.SystemInfoRequestCommand, "ui.updates", null, BusPriority.High, "读取 BIOS 信息");
        if (!_installedRequested)
        {
            _installedRequested = true;
            App.Bus.Publish(BusArbitrationId.InstalledDriversRequest, "ui.updates", null, BusPriority.Normal, "读取已安装驱动");
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        foreach (var s in _subs) s.Dispose();
        _subs.Clear();
        base.OnNavigatedFrom(e);
    }

    // ───────────────────────── Vane ─────────────────────────

    private void AppCheck_Click(object sender, RoutedEventArgs e)
    {
        AppCheckButton.IsEnabled = false;
        AppStatusText.Text = $"当前版本 {UpdateChecks.CurrentVersion}，正在检查…";
        App.Bus.Publish(BusArbitrationId.AppUpdateCheckCommand, "ui.updates", null, BusPriority.High, "检查 Vane 新版本");
    }

    private void ShowAppResult(AppUpdateInfo info)
    {
        _releaseUrl = info.ReleaseUrl;
        AppStatusText.Text = info switch
        {
            { Error: { } err } => $"当前版本 {info.Current}。{err}",
            { HasUpdate: true } => $"当前版本 {info.Current}，有新版本 {info.Latest}",
            _ => $"当前版本 {info.Current}，已是最新"
        };
        AppReleaseButton.Visibility = info.HasUpdate || info.Error is null ? Visibility.Visible : Visibility.Collapsed;
        AppReleaseButton.Content = info.HasUpdate ? "下载新版本" : "打开发布页";
        AppCheckButton.IsEnabled = true;
    }

    private void AppRelease_Click(object sender, RoutedEventArgs e) => OpenUrl(_releaseUrl ?? UpdateChecks.ReleasesPage);

    // ───────────────────────── BIOS ─────────────────────────

    private void ShowBios(SystemInfoPayload info)
    {
        _boardModel = info.MotherboardProduct;
        var age = DateTime.TryParseExact(info.BiosReleaseDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? (DateTime.Today - date).Days
            : -1;
        var ageText = age switch
        {
            < 0 => "",
            < 60 => $"，{age} 天前发布",
            _ => $"，约 {age / 30} 个月前发布"
        };
        BiosText.Text = $"{info.MotherboardProduct}  ·  {info.BiosVersion}（{info.BiosReleaseDate}{ageText}）";
        BiosLinkButton.IsEnabled = !string.IsNullOrWhiteSpace(_boardModel) && _boardModel != "Unknown";
    }

    private void BiosLink_Click(object sender, RoutedEventArgs e)
    {
        if (_boardModel is { } model) OpenUrl(UpdateChecks.GigabyteSearchUrl(model));
    }

    // ───────────────────────── 驱动 ─────────────────────────

    private void DriverCheck_Click(object sender, RoutedEventArgs e)
    {
        DriverCheckButton.IsEnabled = false;
        DriverProgress.Visibility = Visibility.Visible;
        OpenWindowsUpdateButton.Visibility = Visibility.Collapsed;
        DriverUpdateList.ItemsSource = null;
        DriverStatusText.Text = "正在查询 Windows 更新…";
        App.Bus.Publish(BusArbitrationId.DriverUpdateSearchCommand, "ui.updates", null, BusPriority.High, "查询驱动更新");
    }

    private void ShowDriverResult(DriverUpdatesResult result)
    {
        DriverProgress.Visibility = Visibility.Collapsed;
        DriverCheckButton.IsEnabled = true;
        DriverCheckButton.Content = "重新检查";

        if (result.Error is not null)
        {
            DriverStatusText.Text = $"查询失败：{result.Error}";
            return;
        }

        DriverUpdateList.ItemsSource = result.Updates;
        DriverStatusText.Text = result.Updates.Count == 0
            ? $"没有可用的驱动更新（{result.CheckedAt:HH:mm} 检查）"
            : $"有 {result.Updates.Count} 个驱动更新。Windows 更新里的驱动不一定比现有的新，安装前请看清日期。";
        OpenWindowsUpdateButton.Visibility = result.Updates.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenWindowsUpdate_Click(object sender, RoutedEventArgs e) => OpenUrl("ms-settings:windowsupdate-optionalupdates");

    private void RefreshInstalled_Click(object sender, RoutedEventArgs e) =>
        App.Bus.Publish(BusArbitrationId.InstalledDriversRequest, "ui.updates", null, BusPriority.Normal, "读取已安装驱动");

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }
}
