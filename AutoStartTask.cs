using System.Diagnostics;

namespace SteamHelper;

/// <summary>
/// 开机静默自启：用「任务计划程序 + 最高权限（/RL HIGHEST）」而不是注册表 Run。
/// 注册表 Run 每次开机都会因为 UAC 弹一次确认框；计划任务不会。
/// 本程序清单里已是 requireAdministrator，所以创建任务本身不会再额外弹 UAC。
/// </summary>
public static class AutoStartTask
{
    private const string TaskName = "SteamHelper-Silent";

    public static bool IsEnabled()
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/query /tn \"{TaskName}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p == null) return false;
            p.WaitForExit(6000);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static (bool ok, string message) Set(bool enable)
    {
        try
        {
            var exe = System.IO.Path.Combine(AppContext.BaseDirectory, "SteamHelper.exe");
            var args = enable
                ? "/create /tn \"" + TaskName + "\" /tr \"\\\"" + exe + "\\\"\" /sc onlogon /rl highest /f"
                : "/delete /tn \"" + TaskName + "\" /f";

            var psi = new ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p == null) return (false, "无法启动 schtasks.exe。");
            p.WaitForExit(10000);

            if (p.ExitCode == 0)
                return enable
                    ? (true, "已设为开机自启（任务计划程序 · 最高权限 · 静默启动，不弹 UAC）。")
                    : (true, "已取消开机自启（计划任务已删除）。");

            var err = p.StandardError.ReadToEnd();
            return (false, "计划任务操作失败：" + (string.IsNullOrWhiteSpace(err) ? ("退出码 " + p.ExitCode) : err.Trim()));
        }
        catch (Exception ex)
        {
            return (false, "计划任务操作异常：" + ex.Message);
        }
    }
}
