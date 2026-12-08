using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace SteamHelper;

/// <summary>
/// 彻底卸载：删计划任务、注册表、自启项、全部配置与缓存，最后删除安装目录。
/// 顺序很重要 —— 先能删的都删掉，程序目录放到最后（由外部 cmd 延迟删除，避免删掉自己正在用的 DLL）。
/// </summary>
public static class Uninstaller
{
    public const string TaskName = "SteamHelper-Silent";

    /// <summary>列出将要删除的内容（给确认弹窗用）。</summary>
    public static List<string> Plan()
    {
        var list = new List<string>();
        list.Add("计划任务：" + TaskName);
        list.Add(@"注册表：HKCU\Software\SteamHelper、HKLM\Software\SteamHelper");
        list.Add(@"自启项：HKCU\...\CurrentVersion\Run\SteamHelper");
        list.Add("数据目录：" + AppPaths.Root);
        list.Add("本地缓存：" + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamHelper"));
        list.Add("程序目录：" + AppContext.BaseDirectory);
        return list;
    }

    /// <summary>执行清理，返回每步结果。</summary>
    public static List<string> Purge()
    {
        var log = new List<string>();

        // ① 计划任务
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/delete /tn \"{TaskName}\" /f")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(8000);
            log.Add(p != null && p.ExitCode == 0 ? "计划任务已删除" : "计划任务不存在或删除失败");
        }
        catch (Exception ex) { log.Add("计划任务：" + ex.Message); }

        // ② 注册表
        foreach (var (hive, path) in new[]
                 {
                     (Registry.CurrentUser, @"Software\SteamHelper"),
                     (Registry.LocalMachine, @"Software\SteamHelper")
                 })
        {
            try
            {
                hive.DeleteSubKeyTree(path, false);
                log.Add("已删注册表 " + path);
            }
            catch (Exception ex) { log.Add("注册表 " + path + "：" + ex.Message); }
        }

        // ③ 自启项
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            if (run?.GetValue("SteamHelper") != null)
            {
                run.DeleteValue("SteamHelper", false);
                log.Add("已删自启项 SteamHelper");
            }
        }
        catch (Exception ex) { log.Add("自启项：" + ex.Message); }

        // ④ 配置与缓存目录
        foreach (var dir in new[]
                 {
                     AppPaths.Root,
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamHelper")
                 })
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                    log.Add("已删目录 " + dir);
                }
            }
            catch (Exception ex) { log.Add("目录 " + dir + "：" + ex.Message); }
        }

        return log;
    }

    /// <summary>安排删除程序目录（自身进程退出后由 cmd 执行），然后退出程序。</summary>
    public static void ScheduleSelfDelete()
    {
        try
        {
            var dir = AppContext.BaseDirectory.TrimEnd('\\');
            var psi = new ProcessStartInfo("cmd.exe",
                $"/c timeout /t 3 /nobreak >nul & rmdir /s /q \"{dir}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            Process.Start(psi);
        }
        catch { }
    }
}
