using OpenGCC.Bus;
using OpenGCC.Bus.Payloads;

namespace OpenGCC.Modules.Updates;

/// <summary>
/// 更新检查模块：响应总线上的检查请求，结果以报告帧广播。
/// 网络请求和 Windows 更新查询都很慢（可达几十秒），放到后台执行，不阻塞总线派发；
/// 同一种检查进行中时重复请求会被忽略。
/// </summary>
public sealed class UpdateNode : BusNodeBase
{
    private readonly Gate _appCheck = new();
    private readonly Gate _driverSearch = new();
    private readonly Gate _installed = new();

    public override string NodeId => "mod.updates";
    public override string DisplayName => "更新检查";
    public override string Category => "Updates";

    protected override Task OnStartAsync(CancellationToken ct)
    {
        StatusMessage = "空闲";

        Subscribe(BusArbitrationId.AppUpdateCheckCommand, _ =>
        {
            _appCheck.Run(async () =>
            {
                StatusMessage = "正在检查 Vane 新版本";
                var info = await UpdateChecks.CheckAppAsync(ct);
                StatusMessage = info.Error ?? (info.HasUpdate ? $"有新版本 {info.Latest}" : "Vane 已是最新");
                Publish(BusArbitrationId.AppUpdateReport, info, BusPriority.Normal, StatusMessage);
            });
            return Task.CompletedTask;
        });

        Subscribe(BusArbitrationId.DriverUpdateSearchCommand, _ =>
        {
            _driverSearch.Run(async () =>
            {
                StatusMessage = "正在查询 Windows 更新";
                var result = await UpdateChecks.SearchDriverUpdatesAsync(ct);
                StatusMessage = result.Error ?? $"{result.Updates.Count} 个驱动更新";
                Publish(BusArbitrationId.DriverUpdatesReport, result, BusPriority.Normal, StatusMessage);
            });
            return Task.CompletedTask;
        });

        Subscribe(BusArbitrationId.InstalledDriversRequest, _ =>
        {
            _installed.Run(() =>
            {
                var drivers = UpdateChecks.GetInstalledDrivers();
                Publish(BusArbitrationId.InstalledDriversReport, drivers, BusPriority.Normal, $"{drivers.Count} 个已安装驱动");
                return Task.CompletedTask;
            });
            return Task.CompletedTask;
        });

        return Task.CompletedTask;
    }

    /// <summary>同一种检查同一时间只跑一个，在线程池执行。</summary>
    private sealed class Gate
    {
        private int _busy;

        public void Run(Func<Task> work)
        {
            if (Interlocked.Exchange(ref _busy, 1) == 1) return;
            _ = Task.Run(async () =>
            {
                try { await work(); }
                catch { /* 检查失败只影响本次结果，不影响模块 */ }
                finally { Volatile.Write(ref _busy, 0); }
            });
        }
    }
}
