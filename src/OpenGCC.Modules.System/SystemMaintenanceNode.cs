using System.Management;
using System.ServiceProcess;
using OpenGCC.Bus;
using OpenGCC.Bus.Payloads;

namespace OpenGCC.Modules.System;

/// <summary>
/// 系统维护 ECU：读取主板/BIOS/GPU 信息，并扫描管理技嘉官方 GCC 残留后台服务。
/// </summary>
public sealed class SystemMaintenanceNode : BusNodeBase
{
    private static readonly string[] GigabyteKeywords =
    [
        "gigabyte", "gbt", "aorus", "rgbfusion", "easytune", "easyengine", "gigabytecontrolcenter"
    ];

    private readonly SemaphoreSlim _actionGate = new(1, 1);

    public override string NodeId => "mod.system.maintenance";
    public override string DisplayName => "系统信息";
    public override string Category => "System";

    protected override Task OnStartAsync(CancellationToken ct)
    {
        Subscribe(BusArbitrationId.SystemInfoRequestCommand, _ =>
        {
            PublishSystemInfo();
            return Task.CompletedTask;
        });

        Subscribe(BusArbitrationId.GccServicesScanCommand, _ =>
        {
            ScanAndPublishGccServices();
            return Task.CompletedTask;
        });

        Subscribe(BusArbitrationId.GccServiceActionCommand, frame =>
        {
            if (frame.Payload is GccServiceActionPayload cmd)
            {
                // 服务启停最多阻塞 5s：放到后台串行执行，避免卡住总线派发（包括过温保护等 Critical 帧）
                _ = Task.Run(async () =>
                {
                    await _actionGate.WaitAsync();
                    try
                    {
                        ExecuteServiceAction(cmd);
                        Publish(BusArbitrationId.NodeStatusChanged, new NodeStatusPayload(NodeId, DisplayName, EcuNodeState.Online, StatusMessage), BusPriority.Normal, StatusMessage);
                        ScanAndPublishGccServices();
                    }
                    finally
                    {
                        _actionGate.Release();
                    }
                });
            }
            return Task.CompletedTask;
        });

        PublishSystemInfo();
        ScanAndPublishGccServices();
        return Task.CompletedTask;
    }

    private void PublishSystemInfo()
    {
        string manufacturer = "Unknown", product = "Unknown", biosVersion = "Unknown", biosDate = "Unknown";
        var gpus = new List<string>();

        try
        {
            using var boardSearcher = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard");
            foreach (var obj in boardSearcher.Get())
            {
                manufacturer = obj["Manufacturer"]?.ToString()?.Trim() ?? manufacturer;
                product = obj["Product"]?.ToString()?.Trim() ?? product;
                break;
            }

            using var biosSearcher = new ManagementObjectSearcher("SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS");
            foreach (var obj in biosSearcher.Get())
            {
                biosVersion = obj["SMBIOSBIOSVersion"]?.ToString()?.Trim() ?? biosVersion;
                var rawDate = obj["ReleaseDate"]?.ToString();
                if (!string.IsNullOrEmpty(rawDate) && rawDate.Length >= 8)
                {
                    biosDate = $"{rawDate[..4]}-{rawDate[4..6]}-{rawDate[6..8]}";
                }
                break;
            }

            using var gpuSearcher = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
            foreach (var obj in gpuSearcher.Get())
            {
                var name = obj["Name"]?.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(name)) gpus.Add(name);
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"读取失败：{ex.Message}";
        }

        var info = new SystemInfoPayload(manufacturer, product, biosVersion, biosDate, gpus);
        StatusMessage = $"{product} (BIOS {biosVersion})";
        Publish(BusArbitrationId.SystemInfoReport, info, BusPriority.Normal, $"{product} | BIOS {biosVersion}");
    }

    private void ScanAndPublishGccServices()
    {
        var list = new List<GccServiceInfo>();
        try
        {
            foreach (var svc in ServiceController.GetServices())
            {
                using (svc)
                {
                    try
                    {
                        var combined = $"{svc.ServiceName} {svc.DisplayName}".ToLowerInvariant();
                        if (GigabyteKeywords.Any(k => combined.Contains(k)))
                        {
                            list.Add(new GccServiceInfo(
                                svc.ServiceName,
                                svc.DisplayName,
                                svc.Status.ToString(),
                                svc.StartType.ToString()));
                        }
                    }
                    catch
                    {
                        // 单个服务查询被拒（如受保护服务）不应让整个扫描失败
                    }
                }
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"服务扫描失败: {ex.Message}";
        }

        Publish(BusArbitrationId.GccServicesReport, list, BusPriority.Normal, $"发现 {list.Count} 个技嘉相关服务");
    }

    private void ExecuteServiceAction(GccServiceActionPayload cmd)
    {
        try
        {
            using var svc = new ServiceController(cmd.ServiceName);
            if (cmd.Action == GccServiceAction.Stop && svc.Status == ServiceControllerStatus.Running)
            {
                svc.Stop();
                svc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(5));
                StatusMessage = $"已停止服务 {cmd.ServiceName}";
            }
            else if (cmd.Action == GccServiceAction.Start && svc.Status == ServiceControllerStatus.Stopped)
            {
                svc.Start();
                svc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(5));
                StatusMessage = $"已启动服务 {cmd.ServiceName}";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"操作 {cmd.ServiceName} 失败：{ex.Message}";
        }
    }
}
