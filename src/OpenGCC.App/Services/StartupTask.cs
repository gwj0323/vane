using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace OpenGCC.App.Services;

/// <summary>
/// 开机自启动：用"计划任务（登录时运行，最高权限）"实现。
/// 程序清单要求管理员权限，Windows 会静默跳过注册表 Run 键里的提权程序，
/// 而以最高权限运行的登录任务可以在不弹 UAC 的情况下启动。
/// </summary>
public static class StartupTask
{
    public const string TaskName = "Vane 风翎 开机启动";
    public const string BackgroundArgument = "--background";

    public static async Task<bool> IsEnabledAsync()
    {
        var (exitCode, _) = await RunSchtasksAsync($"/Query /TN \"{TaskName}\"");
        return exitCode == 0;
    }

    /// <summary>创建（或覆盖）登录任务。失败时返回错误信息。</summary>
    public static async Task<string?> EnableAsync()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return "无法确定程序路径";

        var user = WindowsIdentity.GetCurrent().Name;
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>登录 Windows 后在后台启动 Vane 风翎</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{SecurityElement.Escape(user)}</UserId>
                  <Delay>PT5S</Delay>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{SecurityElement.Escape(user)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <AllowHardTerminate>true</AllowHardTerminate>
                <Priority>7</Priority>
                <Enabled>true</Enabled>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{SecurityElement.Escape(exe)}</Command>
                  <Arguments>{BackgroundArgument}</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;

        // schtasks /XML 要求 UTF-16 文件
        var xmlPath = Path.Combine(Path.GetTempPath(), $"vane-startup-{Guid.NewGuid():N}.xml");
        try
        {
            await File.WriteAllTextAsync(xmlPath, xml, Encoding.Unicode);
            var (exitCode, output) = await RunSchtasksAsync($"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F");
            return exitCode == 0 ? null : Describe(output);
        }
        finally
        {
            try { File.Delete(xmlPath); } catch { }
        }
    }

    public static async Task<string?> DisableAsync()
    {
        if (!await IsEnabledAsync()) return null;
        var (exitCode, output) = await RunSchtasksAsync($"/Delete /TN \"{TaskName}\" /F");
        return exitCode == 0 ? null : Describe(output);
    }

    private static string Describe(string output)
    {
        var text = output.Trim();
        if (text.Contains("Access is denied", StringComparison.OrdinalIgnoreCase) || text.Contains("拒绝访问"))
        {
            return "需要以管理员身份运行 Vane";
        }
        return string.IsNullOrEmpty(text) ? "计划任务操作失败" : text;
    }

    private static async Task<(int ExitCode, string Output)> RunSchtasksAsync(string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi);
            if (proc is null) return (-1, "无法启动 schtasks");
            var stdout = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            return (proc.ExitCode, (await stderr) + (await stdout));
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
