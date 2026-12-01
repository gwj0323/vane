using System.Diagnostics;
using System.Management;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using OpenGCC.Bus.Payloads;

namespace OpenGCC.Modules.Updates;

/// <summary>
/// 更新检查的具体实现（不依赖界面）：
/// - Vane 本身：GitHub Releases 最新版本；
/// - 驱动：Windows 更新（Windows Update Agent）里尚未安装的驱动，只检查不安装；
/// - 已安装的关键驱动版本：WMI。
/// BIOS 没有公开接口可查，不在这里；Vane 也不会刷写 BIOS。
/// </summary>
public static class UpdateChecks
{
    public const string Repository = "gwj0323/vane";
    public static string ReleasesPage => $"https://github.com/{Repository}/releases";

    /// <summary>当前程序版本（取入口程序集，界面和后台服务版本一致）。</summary>
    public static Version CurrentVersion
    {
        get
        {
            var v = (Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly()).GetName().Version;
            return v is null ? new Version(0, 0, 0) : new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    /// <summary>解析 "v1.2.3" / "1.2" 这类标签；无法识别时返回 null。</summary>
    public static Version? ParseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var text = tag.Trim().TrimStart('v', 'V');
        var dash = text.IndexOf('-');            // 去掉 "-beta" 之类的后缀
        if (dash > 0) text = text[..dash];
        if (!Version.TryParse(text, out var v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    public static async Task<AppUpdateInfo> CheckAppAsync(CancellationToken ct = default)
    {
        var current = CurrentVersion;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            // GitHub API 要求 User-Agent；只发送通用程序名和版本
            http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Vane", current.ToString()));
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var resp = await http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", ct);
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                return new AppUpdateInfo(current.ToString(), null, ReleasesPage, false, "还没有发布过版本");
            }
            resp.EnsureSuccessStatusCode();

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var tag = doc.RootElement.GetProperty("tag_name").GetString();
            var url = doc.RootElement.TryGetProperty("html_url", out var u) ? u.GetString() : ReleasesPage;
            var latest = ParseTag(tag);
            return latest is null
                ? new AppUpdateInfo(current.ToString(), null, url, false, $"无法识别版本号 {tag}")
                : new AppUpdateInfo(current.ToString(), latest.ToString(), url, latest > current, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new AppUpdateInfo(current.ToString(), null, ReleasesPage, false, "无法连接 GitHub");
        }
        catch (Exception ex)
        {
            return new AppUpdateInfo(current.ToString(), null, ReleasesPage, false, ex.Message);
        }
    }

    /// <summary>
    /// 通过 Windows Update Agent 查询尚未安装的驱动更新。
    /// 用独立的 PowerShell 进程调用 COM 接口：查询可能耗时几十秒，COM 异常也不会影响主程序。
    /// </summary>
    public static async Task<DriverUpdatesResult> SearchDriverUpdatesAsync(CancellationToken ct = default)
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
                return new DriverUpdatesResult([], string.IsNullOrEmpty(err) ? "Windows 更新查询失败" : err.Split('\n', 2)[0].Trim(), DateTimeOffset.Now);
            }

            return new DriverUpdatesResult(ParseDriverUpdatesJson(output), null, DateTimeOffset.Now);
        }
        catch (OperationCanceledException)
        {
            return new DriverUpdatesResult([], "查询超时", DateTimeOffset.Now);
        }
        catch (Exception ex)
        {
            return new DriverUpdatesResult([], ex.Message, DateTimeOffset.Now);
        }
    }

    /// <summary>解析查询脚本输出的 JSON 数组（独立出来便于测试）。</summary>
    public static IReadOnlyList<DriverUpdateInfo> ParseDriverUpdatesJson(string json)
    {
        var list = JsonSerializer.Deserialize<List<WuaItem>>(json) ?? [];
        return list.Select(i => new DriverUpdateInfo(i.Title ?? "", i.Class ?? "", i.Date ?? "")).ToList();
    }

    /// <summary>显卡、网卡、声卡、蓝牙当前安装的第三方驱动版本。</summary>
    public static IReadOnlyList<InstalledDriverInfo> GetInstalledDrivers()
    {
        var result = new List<InstalledDriverInfo>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT DeviceClass, DeviceName, DriverVersion, DriverDate, DriverProviderName FROM Win32_PnPSignedDriver " +
                "WHERE DeviceClass = 'DISPLAY' OR DeviceClass = 'NET' OR DeviceClass = 'MEDIA' OR DeviceClass = 'BLUETOOTH'");
            foreach (var obj in searcher.Get())
            {
                var provider = obj["DriverProviderName"]?.ToString() ?? "";
                var name = obj["DeviceName"]?.ToString() ?? "";
                if (!IsRelevantDriver(name, provider)) continue;

                var date = obj["DriverDate"]?.ToString() is { Length: >= 8 } raw ? $"{raw[..4]}-{raw[4..6]}-{raw[6..8]}" : "";
                result.Add(new InstalledDriverInfo(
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

    /// <summary>微软自带的通用驱动、VPN 与虚拟设备不在关注范围。</summary>
    public static bool IsRelevantDriver(string deviceName, string provider) =>
        !string.IsNullOrWhiteSpace(deviceName)
        && !provider.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)
        && !deviceName.Contains("VPN", StringComparison.OrdinalIgnoreCase)
        && !deviceName.Contains("Virtual", StringComparison.OrdinalIgnoreCase);

    /// <summary>技嘉官网按型号搜索的入口（官网没有公开的 BIOS 查询接口）。</summary>
    public static string GigabyteSearchUrl(string boardModel) =>
        $"https://www.gigabyte.com/Search?kw={Uri.EscapeDataString(boardModel)}";

    private static string ClassLabel(string? deviceClass) => deviceClass?.ToUpperInvariant() switch
    {
        "DISPLAY" => "显卡",
        "NET" => "网络",
        "MEDIA" => "音频",
        "BLUETOOTH" => "蓝牙",
        _ => deviceClass ?? ""
    };

    private sealed class WuaItem
    {
        public string? Title { get; set; }
        public string? Class { get; set; }
        public string? Date { get; set; }
    }
}
