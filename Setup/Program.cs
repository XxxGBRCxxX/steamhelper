using System.Diagnostics;
using System.IO.Compression;
using Microsoft.Win32;

namespace SteamHelperSetup;

internal static class Program
{
    private static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string RoamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    /// <summary>默认装到 %LOCALAPPDATA%\Programs\SteamHelper；写不进去时按 CandidateDirs 依次退让。</summary>
    public static string TargetDir { get; set; } = DefaultDir;

    public static string DefaultDir => Path.Combine(LocalAppData, "Programs", "SteamHelper");

    public static string[] CandidateDirs => new[]
    {
        DefaultDir,
        Path.Combine(LocalAppData, "SteamHelper"),
        Path.Combine(RoamingAppData, "SteamHelper", "app"),
        @"C:\SteamHelper",
        Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\", "SteamHelper"),
    };

    /// <summary>
    /// 安装日志固定在 %LOCALAPPDATA%\SteamHelper\setup.log。
    /// 以前放 %TEMP%，出问题时那台机器的 TEMP 未必写得上（这台就被安全软件挡过），
    /// 一写不上就等于没有日志。这里写不进就退回 TEMP，两条路都走不通也不影响安装。
    /// </summary>
    private static string LogPath
    {
        get
        {
            try
            {
                var dir = Path.Combine(LocalAppData, "SteamHelper");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "setup.log");
            }
            catch { return Path.Combine(Path.GetTempPath(), "steamhelper-setup.log"); }
        }
    }

    /// <summary>装完之后把安装位置记进注册表，下次安装/卸载都以它为准。</summary>
    public static string? RegistryInstallPath
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\SteamHelper");
                return key?.GetValue("InstallPath") as string;
            }
            catch { return null; }
        }
        set
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(@"Software\SteamHelper");
                if (string.IsNullOrWhiteSpace(value)) key.DeleteValue("InstallPath", false);
                else key.SetValue("InstallPath", value!);
            }
            catch { }
        }
    }

    /// <summary>「设置 → 应用」里看到的那一项。</summary>
    public static string UninstallKeyPath => @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SteamHelper";

    public static string VersionText
    {
        get
        {
            var v = typeof(Program).Assembly.GetName().Version;
            return v == null ? "0.0.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
    }

    /// <summary>
    /// 写卸载注册项（HKCU，用户级安装不该写 HKLM）。
    /// 以前完全没有这一项：装完在「设置 → 应用」里找不到 SteamHelper，只能手动删目录。
    /// </summary>
    public static void WriteUninstallEntry(string dir)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(UninstallKeyPath);
            if (key == null) return;

            var exe = Path.Combine(dir, "SteamHelper.exe");
            var self = Environment.ProcessPath ?? "";
            key.SetValue("DisplayName", "SteamHelper");
            key.SetValue("DisplayVersion", VersionText);
            key.SetValue("Publisher", "SteamHelper");
            key.SetValue("DisplayIcon", exe + ",0");
            key.SetValue("InstallLocation", dir);
            // 卸载由安装包自己完成：/S /uninstall（静默，删目录前会先结束进程）
            key.SetValue("UninstallString", "\"" + self + "\" /uninstall");
            key.SetValue("QuietUninstallString", "\"" + self + "\" /S /uninstall");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        catch (Exception ex) { Log("write uninstall entry failed " + ex.Message); }
    }

    public static void DeleteUninstallEntry()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKeyPath, false); }
        catch (Exception ex) { Log("delete uninstall entry failed " + ex.Message); }
    }

    /// <summary>
    /// 卸载：结束进程 → 删桌面/开始菜单快捷方式 → 清自启 → 删注册项 → 删安装目录。
    /// keepData=false 时连 %APPDATA%\SteamHelper（设置/缓存/备份）一起删。
    /// </summary>
    public static (bool ok, string message) Uninstall(bool keepData, string? dir = null)
    {
        try
        {
            KillRunning();

            var target = dir ?? FindExistingInstall() ?? RegistryInstallPath;
            if (string.IsNullOrWhiteSpace(target))
                return (false, "没有找到已安装的 SteamHelper。");

            try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "SteamHelper.lnk")); } catch { }
            try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "SteamHelper.lnk")); } catch { }

            SetAutoStart(false);
            DeleteUninstallEntry();
            RemoveAutoStartTask();

            if (!keepData)
            {
                var data = Path.Combine(RoamingAppData, "SteamHelper");
                try { if (Directory.Exists(data)) Directory.Delete(data, true); } catch { }
            }

            // 安装目录可能正被本进程占用（安装包一般不在安装目录里，这里仍做延迟兜底）
            RemoveDir(target);
            RegistryInstallPath = null;

            if (Directory.Exists(target))
                return (false, "部分文件被占用，已安排稍后删除：" + target);
            return (true, "已卸载：" + target);
        }
        catch (Exception ex)
        {
            Log("uninstall failed " + ex.Message);
            return (false, ex.Message);
        }
    }

    /// <summary>找出已经装过的那一份（注册表 → 默认目录 → 候选目录），没有就回 null。</summary>
    public static string? FindExistingInstall()
    {
        string? Check(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return null;
            try
            {
                return File.Exists(Path.Combine(dir!, "SteamHelper.exe")) ? Path.GetFullPath(dir!) : null;
            }
            catch { return null; }
        }

        var byRegistry = Check(RegistryInstallPath);
        if (byRegistry != null) return byRegistry;

        foreach (var dir in CandidateDirs)
        {
            var hit = Check(dir);
            if (hit != null) return hit;
        }
        return null;
    }

    /// <summary>把正在运行的 SteamHelper 关掉，否则解压时会撞「文件被占用」。</summary>
    public static void KillRunning()
    {
        try
        {
            foreach (var p in Process.GetProcessesByName("SteamHelper"))
            {
                try { p.Kill(true); } catch { }
            }
            Thread.Sleep(400);
        }
        catch { }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "taskkill",
                Arguments = "/F /IM SteamHelper.exe /T",
                CreateNoWindow = true,
                UseShellExecute = false
            };
            Process.Start(psi)?.WaitForExit(3000);
        }
        catch { }
    }

    /// <summary>删掉旧版本目录（先试直接删，删不掉就排一个延迟删除）。</summary>
    public static void RemoveDir(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return;
        try
        {
            if (!Directory.Exists(dir)) return;
            if (string.Equals(Path.GetFullPath(dir), Path.GetFullPath(TargetDir), StringComparison.OrdinalIgnoreCase)) return;

            for (var i = 0; i < 3; i++)
            {
                try { Directory.Delete(dir, true); }
                catch { Thread.Sleep(300); }
                if (!Directory.Exists(dir)) break;
            }

            if (Directory.Exists(dir))
            {
                // 有文件被占用：交给 cmd 三秒后删
                Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd",
                    Arguments = "/c timeout /t 3 >nul & rmdir /s /q \"" + dir + "\"",
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
            }
            Log("removed old dir " + dir + " exists=" + Directory.Exists(dir));
        }
        catch (Exception ex) { Log("remove old dir failed " + ex.Message); }
    }

    /// <summary>删掉开机自启的计划任务（旧路径那条），应用启动时会按新路径重建。</summary>
    public static void RemoveAutoStartTask()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks",
                Arguments = "/delete /tn \"SteamHelper-Silent\" /f",
                CreateNoWindow = true,
                UseShellExecute = false
            })?.WaitForExit(4000);
        }
        catch { }
    }

    private static void Log(string text)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {text}{Environment.NewLine}";
        try { File.AppendAllText(LogPath, line); }
        catch { }
        // 静默安装时没有窗口，控制台那一路是唯一能看到「到底停在哪一步」的地方
        try { Console.Error.Write(line); }
        catch { }
    }

    [STAThread]
    private static void Main(string[] args)
    {
        Log("start args=" + string.Join(" ", args));

        var silent = args.Any(a => a.Equals("/S", StringComparison.OrdinalIgnoreCase));

        // 卸载：安装包自己就是卸载程序（安装时已把本 exe 的路径写进「设置 → 应用」）。
        if (args.Any(a => a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase)
                          || a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)))
        {
            var keepData = args.Any(a => a.Equals("/keepdata", StringComparison.OrdinalIgnoreCase));
            var (ok, message) = Uninstall(keepData);
            Log("uninstall ok=" + ok + " " + message);

            if (!silent)
            {
                MessageBox.Show(message + (ok ? "\n\n感谢使用 SteamHelper。" : ""),
                    "SteamHelper 卸载", MessageBoxButtons.OK,
                    ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            }
            Environment.Exit(ok ? 0 : 1);
        }

        if (silent)
        {
            // 自定义安装目录：/D=<路径> 或 --dir=<路径>（路径里的空格用引号括起来即可）
            var preferred = args
                .Select(a => a.StartsWith("/D=", StringComparison.OrdinalIgnoreCase) ? a[3..]
                           : a.StartsWith("--dir=", StringComparison.OrdinalIgnoreCase) ? a[6..]
                           : a.StartsWith("/DIR=", StringComparison.OrdinalIgnoreCase) ? a[5..]
                           : null)
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

            var (ok, message) = ExtractPayload(preferred);
            Log("extract ok=" + ok + " msg=" + message);
            if (!ok) Environment.Exit(1);

            SetAutoStart(args.Any(a => a.Equals("/AUTOSTART", StringComparison.OrdinalIgnoreCase)));
            var desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "SteamHelper.lnk");
            CreateShortcut(desktop);
            WriteUninstallEntry(TargetDir);
            Log("silent done");
            Environment.Exit(0);
        }

        // EnableVisualStyles 会在 %TEMP% 里建一个激活上下文临时文件（形如 fgttytov.1vp）。
        // 有些机器上这块目录被安全软件挡住，CreateFile 直接 Access denied，整个安装包当场崩掉
        // （退出码 0xE0434352）。视觉样式只是「控件长得更现代」，没有它照样能装，
        // 所以这里兜住：失败就退到不带视觉样式，绝不让安装程序自己死在启动阶段。
        try
        {
            ApplicationConfiguration.Initialize();
        }
        catch (Exception ex)
        {
            Log("visual styles failed: " + ex.Message);
            try { Application.SetHighDpiMode(HighDpiMode.SystemAware); } catch { }
        }

        Application.Run(new InstallerForm());
    }

    /// <summary>解压到指定目录；失败会依次尝试候选目录。返回实际安装目录。</summary>
    public static (bool ok, string message) ExtractPayload(string? preferred = null)
    {
        // 装之前先关掉旧版本，否则 DLL 被占用会解压失败
        KillRunning();

        // 记住装之前的那一份，成功后把它删掉，避免一台机器上出现两个 SteamHelper
        var previous = FindExistingInstall();
        Log("previous install=" + (previous ?? "(none)"));

        var tried = new List<string>();
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(preferred)) list.Add(preferred);
        list.AddRange(CandidateDirs.Where(d => !list.Contains(d, StringComparer.OrdinalIgnoreCase)));

        foreach (var dir in list)
        {
            try
            {
                var asm = typeof(Program).Assembly;
                var resName = asm.GetManifestResourceNames()
                    .FirstOrDefault(n => n.EndsWith("payload.zip", StringComparison.OrdinalIgnoreCase));

                if (resName == null)
                    return (false, "安装包缺少 payload.zip（资源：" + string.Join(",", asm.GetManifestResourceNames()) + "）");

                Directory.CreateDirectory(dir);

                using var stream = asm.GetManifestResourceStream(resName)!;
                using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                zip.ExtractToDirectory(dir, true);

                // 真写进去了才算成功
                if (!File.Exists(Path.Combine(dir, "SteamHelper.exe")))
                    throw new IOException("解压后找不到 SteamHelper.exe");

                TargetDir = dir;
                RegistryInstallPath = dir;
                // 注册「设置 → 应用」里的卸载项；顺带把版本号写进去（发版后用户能看到实际版本）
                WriteUninstallEntry(dir);
                Log("installed to " + dir);

                if (previous != null && !string.Equals(Path.GetFullPath(previous), Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase))
                {
                    RemoveDir(previous);
                    RemoveAutoStartTask();
                    RegistryInstallPath = dir;
                }

                return (true, dir);
            }
            catch (Exception ex)
            {
                tried.Add(dir + " → " + ex.GetType().Name + ": " + ex.Message);
                Log("fail " + dir + " : " + ex.Message);
            }
        }

        return (false, string.Join("\n", tried));
    }

    public static bool CreateShortcut(string lnkPath)
    {
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) return false;

            var exe = Path.Combine(TargetDir, "SteamHelper.exe");
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic lnk = shell.CreateShortcut(lnkPath);
            lnk.TargetPath = exe;
            lnk.WorkingDirectory = TargetDir;
            lnk.IconLocation = exe + ",0";
            lnk.Description = "SteamHelper";
            lnk.Save();
            return File.Exists(lnkPath);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetAutoStart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (enable) key.SetValue("SteamHelper", "\"" + Path.Combine(TargetDir, "SteamHelper.exe") + "\"");
            else key.DeleteValue("SteamHelper", false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void Launch()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(TargetDir, "SteamHelper.exe"),
                WorkingDirectory = TargetDir,
                UseShellExecute = true
            });
        }
        catch { }
    }
}
