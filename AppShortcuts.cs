using System.Diagnostics;
using System.IO;

namespace SteamHelper;

public static class AppShortcuts
{
    public static string DesktopShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "SteamHelper.lnk");

    public static (bool ok, string message) CreateDesktop()
    {
        try
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("拿不到自身路径");
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) throw new InvalidOperationException("WScript.Shell 不可用");

            dynamic shell = Activator.CreateInstance(type)!;
            dynamic lnk = shell.CreateShortcut(DesktopShortcutPath);
            lnk.TargetPath = exe;
            lnk.WorkingDirectory = Path.GetDirectoryName(exe)!;
            lnk.Description = "SteamHelper";
            lnk.IconLocation = exe + ",0";
            lnk.Save();

            return File.Exists(DesktopShortcutPath)
                ? (true, "已在桌面创建快捷方式。")
                : (false, "快捷方式没有写成功（桌面目录不可写？）。");
        }
        catch (Exception ex)
        {
            return (false, "创建失败：" + ex.Message);
        }
    }

    public static void DeleteDesktopShortcut()
    {
        try
        {
            if (File.Exists(DesktopShortcutPath)) File.Delete(DesktopShortcutPath);
        }
        catch
        {
            // 删不掉就留着
        }
    }

    /// <summary>
    /// 卸载：清自启、删快捷方式、按选择清个人数据，最后让一个独立 cmd 在进程退出后删掉程序目录。
    /// 不碰 Steam 本体。
    /// </summary>
    public static (bool ok, string message) Uninstall(bool wipePersonalData)
    {
        var dir = (AppContext.BaseDirectory ?? "").TrimEnd('\\');
        if (string.IsNullOrEmpty(dir)) return (false, "拿不到程序目录。");

        try
        {
            AutoStart.Set(false);
            DeleteDesktopShortcut();
            if (wipePersonalData) DataWipe.Wipe();

            var args = $"/c ping 127.0.0.1 -n 3 >nul & rmdir /s /q \"{dir}\"";
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = args,
                CreateNoWindow = true,
                UseShellExecute = false,
                WorkingDirectory = Path.GetTempPath()
            });

            return (true, dir);
        }
        catch (Exception ex)
        {
            return (false, "卸载失败：" + ex.Message);
        }
    }
}
