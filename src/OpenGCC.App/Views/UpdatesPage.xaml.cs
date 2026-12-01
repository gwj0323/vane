using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using OpenGCC.App.Services;
using OpenGCC.Bus;
using OpenGCC.Bus.Payloads;

namespace OpenGCC.App.Views;

public sealed partial class UpdatesPage : Page
{
    private readonly List<IDisposable> _subs = [];
    private string? _boardModel;
    private string? _releaseUrl;
    private bool _installedLoaded;

    public UpdatesPage()
    {
        InitializeComponent();
        AppStatusText.Text = $"当前版本 {UpdateService.CurrentVersion}";
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        _subs.Add(App.Bus.Subscribe(BusArbitrationId.SystemInfoReport, frame =>
        {
            if (frame.Payload is SystemInfoPayload info)
            {
                DispatcherQueue.TryEnqueue(() => ShowBios(info));
            }
            return Task.CompletedTask;
        }));
        App.Bus.Publish(BusArbitrationId.SystemInfoRequestCommand, "ui.updates", null, BusPriority.High, "读取 BIOS 信息");

        if (!_installedLoaded) _ = LoadInstalledAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        foreach (var s in _subs) s.Dispose();
        _subs.Clear();
        base.OnNavigatedFrom(e);
    }

    // ───────────────────────── Vane ─────────────────────────

    private async void AppCheck_Click(object sender, RoutedEventArgs e)
    {
        AppCheckButton.IsEnabled = false;
        AppStatusText.Text = $"当前版本 {UpdateService.CurrentVersion}，正在检查…";

        var r = await UpdateService.CheckAppAsync();
        _releaseUrl = r.Url;

        AppStatusText.Text = r switch
        {
            { Error: { } err } => $"当前版本 {r.Current}。{err}",
            { HasUpdate: true } => $"当前版本 {r.Current}，有新版本 {r.Latest}",
            _ => $"当前版本 {r.Current}，已是最新"
        };
        AppReleaseButton.Visibility = r.HasUpdate || r.Error is null ? Visibility.Visible : Visibility.Collapsed;
        AppReleaseButton.Content = r.HasUpdate ? "下载新版本" : "打开发布页";
        AppCheckButton.IsEnabled = true;
    }

    private void AppRelease_Click(object sender, RoutedEventArgs e) =>
        UpdateService.OpenUrl(_releaseUrl ?? UpdateService.ReleasesPage);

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
        if (_boardModel is { } model) UpdateService.OpenUrl(UpdateService.GigabyteSearchUrl(model));
    }

    // ───────────────────────── 驱动 ─────────────────────────

    private async void DriverCheck_Click(object sender, RoutedEventArgs e)
    {
        DriverCheckButton.IsEnabled = false;
        DriverProgress.Visibility = Visibility.Visible;
        OpenWindowsUpdateButton.Visibility = Visibility.Collapsed;
        DriverUpdateList.ItemsSource = null;
        DriverStatusText.Text = "正在查询 Windows 更新…";

        var (updates, error) = await UpdateService.SearchDriverUpdatesAsync();

        DriverProgress.Visibility = Visibility.Collapsed;
        DriverCheckButton.IsEnabled = true;
        DriverCheckButton.Content = "重新检查";

        if (error is not null)
        {
            DriverStatusText.Text = $"查询失败：{error}";
            return;
        }

        DriverUpdateList.ItemsSource = updates;
        DriverStatusText.Text = updates.Count == 0
            ? $"没有可用的驱动更新（{DateTime.Now:HH:mm} 检查）"
            : $"有 {updates.Count} 个驱动更新。Windows 更新里的驱动不一定比现有的新，安装前请看清日期。";
        OpenWindowsUpdateButton.Visibility = updates.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenWindowsUpdate_Click(object sender, RoutedEventArgs e) => UpdateService.OpenWindowsUpdate();

    private async Task LoadInstalledAsync()
    {
        _installedLoaded = true;
        var drivers = await Task.Run(UpdateService.GetInstalledDrivers);
        InstalledList.ItemsSource = drivers;
    }

    private void RefreshInstalled_Click(object sender, RoutedEventArgs e) => _ = LoadInstalledAsync();
}
