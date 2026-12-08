using System.IO;

namespace SteamHelper;

/// <summary>Steam 客户端侧的开关：阻止自动更新（steam.cfg）、启动参数。</summary>
public static class SteamConfig
{
    public static string CfgPath => Path.Combine(SteamContext.SteamPath, "steam.cfg");
    public static string SteamExe => Path.Combine(SteamContext.SteamPath, "steam.exe");

    public static bool IsAutoUpdateBlocked()
    {
        try
        {
            if (!File.Exists(CfgPath)) return false;
            var text = File.ReadAllText(CfgPath);
            return text.Contains("BootStrapperInhibitAll=enable", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static (bool ok, string message) SetAutoUpdateBlocked(bool blocked)
    {
        try
        {
            if (!SteamContext.IsRunning && blocked) AccountService.ShutdownSteam();

            if (blocked)
            {
                if (File.Exists(CfgPath))
                {
                    var backup = Path.Combine(AppPaths.Root, "backup");
                    Directory.CreateDirectory(backup);
                    File.Copy(CfgPath, Path.Combine(backup, $"steam.cfg-{DateTime.Now:yyyyMMdd-HHmmss}"), true);
                }

                File.WriteAllText(CfgPath,
                    "BootStrapperInhibitAll=enable\r\nBootStrapperForceSelfUpdate=disable\r\n");
                return (true, "已写入 steam.cfg，Steam 不会再自动更新（重启 Steam 生效）。");
            }

            if (File.Exists(CfgPath)) File.Delete(CfgPath);
            return (true, "已删除 steam.cfg，恢复 Steam 自动更新。");
        }
        catch (Exception ex)
        {
            return (false, "操作失败：" + ex.Message);
        }
    }

    public static (bool ok, string message) RestartWithArgs(string args)
    {
        try
        {
            AccountService.ShutdownSteam();
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = SteamExe,
                Arguments = args ?? "",
                UseShellExecute = true
            };
            System.Diagnostics.Process.Start(psi);
            return (true, "已用参数启动 Steam：" + (string.IsNullOrWhiteSpace(args) ? "(无)" : args));
        }
        catch (Exception ex)
        {
            return (false, "启动失败：" + ex.Message);
        }
    }
}
