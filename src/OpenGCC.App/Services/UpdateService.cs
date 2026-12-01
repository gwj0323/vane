using System.Diagnostics;
using System.Management;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace OpenGCC.App.Services;

public sealed record AppUpdateResult(Version Current, Version? Latest, string? Tag, string? Url, string? Error)
{
    public bool HasUpdate => Latest is not null && Latest > Current;
}

public sealed record DriverUpdate(string Title, string DriverClass, string Date);

public sealed record InstalledDriver(string DeviceClass, string DeviceName, string Version, string Date, string Provider);

/// <summary>
/// 更新检查：
/// - Vane 本身：GitHub Releases 最新版本；
/// - 驱动：Windows 更新（Windows Update Agent）里尚未安装的驱动，只检查不安装，安装交给系统设置；
/// - 已安装的关键驱动版本：WMI。
/// BIOS 没有公开接口可查，只在界面上提供官网入口，Vane 不会刷写 BIOS。
/// </summary>
public static class UpdateService
{
    public const string Repository = "gwj0323/vane";
    public static string ReleasesPage => $"https://github.com/{Repository}/releases";

    public static Version CurrentVersion =>
        Assembly.GetExecutingAssembly().GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);

    public static async Task<AppUpdateResult> CheckAppAsync(CancellationToken ct = default)
    {
        var current = CurrentVersion;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            // GitHub API 要求 User-Agent；只发送通用程序名
            http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Vane", current.ToString()));
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var resp = await http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", ct);
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                return new AppUpdateResult(current, null, null, ReleasesPage, "还没有发布过版本");
            }
            resp.EnsureSuccessStatusCode();

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
            var url = doc.RootElement.TryGetProperty("html_url", out var u) ? u.GetString() : ReleasesPage;
            return Version.TryParse(tag.TrimStart('v', 'V'), out var latest)
                ? new AppUpdateResult(current, latest, tag, url, null)
                : new AppUpdateResult(current, null, tag, url, $"无法识别版本号 {tag}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new AppUpdateResult(current, null, null, ReleasesPage, "无法连接 GitHub");
        }
        catch (Exception ex)
        {
            return new AppUpdateResult(current, null, null, ReleasesPage, ex.Message);
        }
    }

    /// <summary>
    /// 通过 Windows Update Agent 查询尚未安装的驱动更新。
    /// 用独立的 PowerShell 进程调用 COM 接口：查询可能耗时几十秒，且 COM 异常不会影响主程序。
    /// </summary>
    public static async Task<(IReadOnlyList<DriverUpdate> Updates, string? Error)> SearchDriverUpdatesAsync(CancellationToken ct = default)
    {
        const string script = """
            $ErrorActionPreference = 'Stop'
            [Console]::OutputEncoding = [Text.Encoding]::UTF8
            $s = New-Object -ComObject Microsoft.Update.Session
            $r = $s.CreateUpdateSearcher().Search("IsInstalled=0 and Type='Driver'")
            $items = @($r.Updates | ForEach-Object {
                [pscustomobject]@{ Title = $_.Title; Class = [string]$_.DriverClass; Date = $(if ($_.DriverVerDate) { $_.DriverVerDate.ToString('yyyy-MM-dd') } else { '' }) }
            })
            ConvertTo-Json -InputObject $items -Compress
            """;

        try
        {
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 PowerShell");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));

            var stdout = proc.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = proc.StandardError.ReadToEndAsync(timeout.Token);
            await proc.WaitForExitAsync(timeout.Token);

            var output = (await stdout).Trim();
            if (proc.ExitCode != 0 || string.IsNullOrEmpty(output))
            {
                var err = (await stderr).Trim();
                return ([], string.IsNullOrEmpty(err) ? "Windows 更新查询失败" : FirstLine(err));
            }

            var list = JsonSerializer.Deserialize<List<WuaItem>>(output) ?? [];
            return (list.Select(i => new DriverUpdate(i.Title ?? "", i.Class ?? "", i.Date ?? "")).ToList(), null);
        }
        catch (OperationCanceledException)
        {
            return ([], "查询超时");
        }
        catch (Exception ex)
        {
            return ([], ex.Message);
        }
    }

    /// <summary>显卡、网卡、声卡等关键设备当前安装的第三方驱动版本。</summary>
    public static IReadOnlyList<InstalledDriver> GetInstalledDrivers()
    {
        var result = new List<InstalledDriver>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT DeviceClass, DeviceName, DriverVersion, DriverDate, DriverProviderName FROM Win32_PnPSignedDriver " +
                "WHERE DeviceClass = 'DISPLAY' OR DeviceClass = 'NET' OR DeviceClass = 'MEDIA' OR DeviceClass = 'BLUETOOTH'");
            foreach (var obj in searcher.Get())
            {
                var provider = obj["DriverProviderName"]?.ToString() ?? "";
                var name = obj["DeviceName"]?.ToString() ?? "";
                // 微软自带的通用驱动和虚拟设备（VPN、虚拟显示器）不在关注范围
                if (string.IsNullOrWhiteSpace(name) || provider.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.Contains("VPN", StringComparison.OrdinalIgnoreCase) || name.Contains("Virtual", StringComparison.OrdinalIgnoreCase)) continue;

                var date = obj["DriverDate"]?.ToString() is { Length: >= 8 } raw
                    ? $"{raw[..4]}-{raw[4..6]}-{raw[6..8]}"
                    : "";
                result.Add(new InstalledDriver(
                    ClassLabel(obj["DeviceClass"]?.ToString()),
                    name,
                    obj["DriverVersion"]?.ToString() ?? "",
                    date,
                    provider));
            }
        }
        catch
        {
            // WMI 不可用时返回空列表
        }

        return result
            .DistinctBy(d => (d.DeviceName, d.Version))
            .OrderBy(d => d.DeviceClass)
            .ThenBy(d => d.DeviceName)
            .ToList();
    }

    /// <summary>技嘉官网按型号搜索的入口（官网没有公开的 BIOS 查询接口）。</summary>
    public static string GigabyteSearchUrl(string boardModel) =>
        $"https://www.gigabyte.com/Search?kw={Uri.EscapeDataString(boardModel)}";

    public static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    public static void OpenWindowsUpdate() => OpenUrl("ms-settings:windowsupdate-optionalupdates");

    private static string ClassLabel(string? deviceClass) => deviceClass?.ToUpperInvariant() switch
    {
        "DISPLAY" => "显卡",
        "NET" => "网络",
        "MEDIA" => "音频",
        "BLUETOOTH" => "蓝牙",
        _ => deviceClass ?? ""
    };

    private static string FirstLine(string s) => s.Split('\n', 2)[0].Trim();

    private sealed class WuaItem
    {
        public string? Title { get; set; }
        public string? Class { get; set; }
        public string? Date { get; set; }
    }
}
