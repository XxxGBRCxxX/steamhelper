using System.IO;
using Microsoft.Win32;

namespace SteamHelper;

/// <summary>开机自启：优先写注册表 Run，被组策略/ACL 拒了就退到「启动」文件夹快捷方式 / cmd。</summary>
public static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "SteamHelper";

    private static string StartupDir => Environment.GetFolderPath(Environment.SpecialFolder.Startup);
    private static string LnkPath => Path.Combine(StartupDir, "SteamHelper.lnk");
    private static string BatPath => Path.Combine(StartupDir, "SteamHelper.cmd");

    public static bool IsEnabled()
    {
        if (AutoStartTask.IsEnabled()) return true;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            if (key?.GetValue(RunName) != null) return true;
        }
        catch
        {
            // 注册表读不到就看启动文件夹
        }
        return File.Exists(LnkPath) || File.Exists(BatPath);
    }

    public static string CurrentMethod()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            if (key?.GetValue(RunName) != null) return "注册表 Run";
        }
        catch
        {
            // 忽略
        }
        if (File.Exists(LnkPath)) return "启动文件夹快捷方式";
        if (File.Exists(BatPath)) return "启动文件夹 cmd";
        return "未设置";
    }

    public static (bool ok, string message) Set(bool enable)
    {
        var errors = new List<string>();
        var local = SetLocal(enable);
        if (local.ok) return local;
        errors.Add("本地：" + local.message);

        // 本进程写不进去（权限/ACL/安全软件）时，交给提权进程再试一次
        var code = Elevator.Run(enable ? "--autostart-on" : "--autostart-off");
        if (code == 0 && IsEnabled() == enable)
            return (true, enable ? "已通过管理员权限写入开机自启。" : "已通过管理员权限关闭开机自启。");

        errors.Add("提权：退出码 " + code);
        return (false, string.Join("　", errors));
    }

    public static (bool ok, string message) SetLocal(bool enable)
    {
        var task = AutoStartTask.Set(enable);
        if (task.ok) return task;
        var exe = Environment.ProcessPath ?? "";
        if (string.IsNullOrEmpty(exe)) return (false, "拿不到自身路径。");

        if (!enable)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
                key?.DeleteValue(RunName, false);
            }
            catch
            {
                // 注册表删不掉也继续删文件
            }
            TryDelete(LnkPath);
            TryDelete(BatPath);
            return (!IsEnabled(), "已关闭开机自启。");
        }

        // 1) 注册表
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
            key.SetValue(RunName, $"\"{exe}\"");
            using var check = Registry.CurrentUser.OpenSubKey(RunKey);
            if (check?.GetValue(RunName) != null)
            {
                TryDelete(LnkPath);
                TryDelete(BatPath);
                return (true, "已设为开机自启（注册表 Run）。");
            }
        }
        catch
        {
            // 被拒绝，走下一步
        }

        // 2) 启动文件夹快捷方式
        try
        {
            Directory.CreateDirectory(StartupDir);
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type != null)
            {
                dynamic shell = Activator.CreateInstance(type)!;
                dynamic lnk = shell.CreateShortcut(LnkPath);
                lnk.TargetPath = exe;
                lnk.WorkingDirectory = Path.GetDirectoryName(exe)!;
                lnk.Description = "SteamHelper";
                lnk.Save();
                if (File.Exists(LnkPath))
                    return (true, "注册表被拒，已改用「启动」文件夹快捷方式。");
            }
        }
        catch
        {
            // 再退一步
        }

        // 3) 借 cmd.exe 写注册表：部分安全软件只拦本进程，不拦系统组件
        try
        {
            var args = $"/c reg add \"HKCU\\{RunKey}\" /v {RunName} /t REG_SZ /d \"\\\"{exe}\\\"\" /f";
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            p?.WaitForExit(6000);
            using var check = Registry.CurrentUser.OpenSubKey(RunKey);
            if (check?.GetValue(RunName) != null)
                return (true, "已通过 cmd 写入注册表 Run（本进程直接写被拒）。");
        }
        catch
        {
            // 继续
        }

        // 4) 启动文件夹 cmd
        try
        {
            Directory.CreateDirectory(StartupDir);
            File.WriteAllText(BatPath, $"@echo off\r\nstart \"\" \"{exe}\"\r\n");
            if (File.Exists(BatPath))
                return (true, "注册表被拒，已改用「启动」文件夹 cmd。");
        }
        catch (Exception ex)
        {
            return (false, "自启设置失败：" + ex.Message);
        }

        return (false, "三种方式都没写成功（可能被安全软件拦了）。");
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 删不掉就留着
        }
    }
}
