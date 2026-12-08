using System.Diagnostics;

namespace SteamHelper;

public static class Elevator
{
    /// <summary>异步拉起提权实例（不等待），用于「以管理员身份重启」。</summary>
    public static bool Start(string arguments)
    {
        try
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("拿不到自身路径");
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arguments,
                UseShellExecute = true,
                Verb = "runas"
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>用管理员身份重新跑自己，等待退出并返回退出码；UAC 取消返回 -1。</summary>
    public static int Run(string arguments)
    {
        try
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("拿不到自身路径");
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arguments,
                UseShellExecute = true,
                Verb = "runas"
            });
            if (p == null) return -1;
            p.WaitForExit();
            return p.ExitCode;
        }
        catch
        {
            return -1;
        }
    }
}
