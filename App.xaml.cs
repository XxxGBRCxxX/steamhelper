using System.IO;
using System.Windows;
using System.Windows.Threading;
using SteamHelper.Accel;

namespace SteamHelper;

public partial class App : Application
{
    public static SettingsStore Settings { get; private set; } = null!;

    /// <summary>托盘菜单点「退出」时置 true，主窗口就不再拦截关闭。</summary>
    public static bool ForceExit { get; set; }

    /// <summary>启动时发现并结束掉的旧实例数量。</summary>
    public static int KilledOld { get; private set; }

    private static DateTime _sessionStart;

    /// <summary>退出时把本次使用时长累加进设置。</summary>
    /// <summary>退出前把本程序对系统做的修改还原（目前是 hosts）。</summary>
    public static void RestoreOnExit()
    {
        try
        {
            if (!Settings.Data.RestoreHostsOnExit) return;
            if (!HostsService.HasBlock()) return;

            // 还原 hosts 需要管理员权限；当前不是管理员就提示用户，而不是静默失败
            if (!HostsService.IsElevated)
            {
                Toast.Show("hosts 里还有本程序写的段，但没有管理员权限无法还原。可在「修复 → 修复下载链路」里手动点还原。", "warn", 6000);
                return;
            }

            HostsService.Restore();
            Toast.Show("已还原 hosts（去掉本程序写入的段）", "ok", 4000);
        }
        catch (Exception ex)
        {
            LogError(ex, "App.RestoreOnExit");
        }
    }

    public static void SaveUsage()
    {
        try
        {
            if (_sessionStart == default) return;
            var mins = (long)(DateTime.Now - _sessionStart).TotalMinutes;
            if (mins <= 0) return;
            Settings.Data.UsageMinutes += mins;
            Settings.Save();
        }
        catch { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // 异常处理必须最先注册：提权判断、等待旧实例这些早期步骤抛出的异常，过去会因为
        // 注册得太晚而直接成为未处理异常（WER 崩、crash.log 里一个字都没有）。
        AppDomain.CurrentDomain.UnhandledException += (_, args) => LogCrash(args.ExceptionObject as Exception);
        DispatcherUnhandledException += OnDispatcherException;

        Settings = SettingsStore.Load();   // 提权判断要用，必须最先加载

        _sessionStart = DateTime.Now;
        Settings.Data.Launches++;

        // ① helper 分支先处理：它们也叫 SteamHelper.exe，但只做一件事然后退出。
        //    过去单实例清理写在它们前面，结果提权子进程一启动就把调用它的界面进程杀掉
        //    （修复页点「一键修复」/设置页勾「开机自启」→ 整个程序凭空消失）。
        if (TryRunHelper(e.Args, out var helperExit))
        {
            Environment.Exit(helperExit);
            return;
        }

        // ② 再清理残留的旧界面实例：只杀「同一份 exe」的进程，别的安装位置的不动
        KillOtherInstances();

        // 默认以管理员方式启动：不是管理员就带 UAC 重开自己（--elevated 防止无限递归）
        try
        {
            if (App.Settings.Data.RunAsAdmin && !IsAdministrator()
                && !e.Args.Any(a => a.Equals("--elevated", StringComparison.OrdinalIgnoreCase))
                && !e.Args.Any(a => a.StartsWith("--hosts-task", StringComparison.OrdinalIgnoreCase)))
            {
                var passthrough = string.Join(" ", e.Args.Select(QuoteArg));
                var args = string.IsNullOrWhiteSpace(passthrough) ? "--elevated" : "--elevated " + passthrough;
                if (Elevator.Start(args)) Environment.Exit(0);
            }
        }
        catch { }

        Notifications.Load();
        ThemeManager.Apply(Settings.Data);
        try { MusicPlayer.ApplySettings(); } catch { /* 音乐失败不影响启动 */ }
        base.OnStartup(e);

        // 成就读写的回归入口：--stats <appid> [输出txt]
        // 只在本进程里跑一次 SteamStats.Read，把结果写文件后退出；不弹窗、不改任何东西。
        if (e.Args.Length >= 2 && e.Args[0].Equals("--stats", StringComparison.OrdinalIgnoreCase))
        {
            var appId = long.TryParse(e.Args[1], out var statAppId) ? statAppId : 0;
            var outPath = e.Args.Length > 2 && !e.Args[2].StartsWith("--", StringComparison.Ordinal)
                ? e.Args[2]
                : Path.Combine(AppPaths.Root, "stats-read.txt");
            Task.Run(() =>
            {
                SteamContext.Reload();   // --stats 是独立进程，没有主窗口那套预热，得自己先把 Steam 路径与账号读出来
                var r = SteamStats.Read(appId);
                var lines = new List<string> { "ok=" + r.Ok, "message=" + r.Message };
                try
                {
                    lines.Add("steamPath=[" + SteamContext.SteamPath + "] roots=" + string.Join("|", LibraryService.GetLibraryRoots()));
                    var all = LibraryService.LoadAll();
                    var hit = all.FirstOrDefault(g => g.AppId == appId);
                    lines.Add("games=" + all.Count + "; hit=" + (hit == null ? "null" : hit.Name + " installed=" + hit.Installed + " path=" + hit.Path));
                }
                catch (Exception ex) { lines.Add("diagErr=" + ex.Message); }
                foreach (var a in r.Items) lines.Add((a.Achieved ? "1" : "0") + "\t" + a.Name + "\t" + a.StateText);
                File.WriteAllLines(outPath, lines, System.Text.Encoding.UTF8);
                Environment.Exit(0);
            });
        }

        // 成就体检：--stats-all [输出txt]
        // 把本机每个已安装游戏都试读一遍，写「哪个能读、读到多少个」，用来判断是账号没这个游戏还是接口不对。
        if (e.Args.Length >= 1 && e.Args[0].Equals("--stats-all", StringComparison.OrdinalIgnoreCase))
        {
            var outPath = e.Args.Length > 1 && !e.Args[1].StartsWith("--", StringComparison.Ordinal)
                ? e.Args[1]
                : Path.Combine(AppPaths.Root, "stats-all.txt");
            Task.Run(() =>
            {
                SteamContext.Reload();
                var lines = new List<string>();
                foreach (var g in LibraryService.LoadAll().Where(g => g.Installed).OrderBy(g => g.Name))
                {
                    try
                    {
                        var r = SteamStats.Read(g.AppId);
                        lines.Add($"{g.AppId}\t{(r.Ok ? "OK" : "NO")}\t{r.Items.Count}\t{g.Name}\t{r.Message}");
                    }
                    catch (Exception ex) { lines.Add($"{g.AppId}\tERR\t0\t{g.Name}\t{ex.Message}"); }
                }
                File.WriteAllLines(outPath, lines, System.Text.Encoding.UTF8);
                Environment.Exit(0);
            });
        }

        // 一键解锁的回归入口：--unlock <appid> [输出txt]
        // 先读一遍拿到成就名，再全部设成已解锁并提交，最后再读一遍确认真的写进去了。
        if (e.Args.Length >= 2 && e.Args[0].Equals("--unlock", StringComparison.OrdinalIgnoreCase))
        {
            var unlockAppId = long.TryParse(e.Args[1], out var uid) ? uid : 0;
            var outPath = e.Args.Length > 2 && !e.Args[2].StartsWith("--", StringComparison.Ordinal)
                ? e.Args[2]
                : Path.Combine(AppPaths.Root, "unlock.txt");
            Task.Run(() =>
            {
                SteamContext.Reload();
                var before = SteamStats.Read(unlockAppId);
                var write = SteamStats.UnlockAll(unlockAppId, before.Items.Select(a => a.Name).ToList());
                var after = SteamStats.Read(unlockAppId);
                var lines = new List<string>
                {
                    "before=" + before.Items.Count + " unlocked=" + before.Items.Count(a => a.Achieved),
                    "writeOk=" + write.Ok + " message=" + write.Message,
                    "after=" + after.Items.Count + " unlocked=" + after.Items.Count(a => a.Achieved)
                };
                File.WriteAllLines(outPath, lines, System.Text.Encoding.UTF8);
                Environment.Exit(0);
            });
        }

        // 撤销入口：--clear <appid> [输出txt]
        // 把已解锁的成就清回未解锁并提交（Steam 服务端的记录不可撤销，见 SteamStats.ClearAll 的说明）。
        if (e.Args.Length >= 2 && e.Args[0].Equals("--clear", StringComparison.OrdinalIgnoreCase))
        {
            var clearAppId = long.TryParse(e.Args[1], out var cid) ? cid : 0;
            var outPath = e.Args.Length > 2 && !e.Args[2].StartsWith("--", StringComparison.Ordinal)
                ? e.Args[2]
                : Path.Combine(AppPaths.Root, "clear.txt");
            Task.Run(() =>
            {
                SteamContext.Reload();
                var before = SteamStats.Read(clearAppId);
                var done = SteamStats.ClearAll(clearAppId, before.Items.Where(a => a.Achieved).Select(a => a.Name).ToList());
                var after = SteamStats.Read(clearAppId);
                File.WriteAllLines(outPath, new[]
                {
                    "before=" + before.Items.Count(a => a.Achieved) + "/" + before.Items.Count,
                    "clearOk=" + done.Ok + " message=" + done.Message,
                    "after=" + after.Items.Count(a => a.Achieved) + "/" + after.Items.Count
                }, System.Text.Encoding.UTF8);
                Environment.Exit(0);
            });
        }

        // 网络守护回归：--net-dump [输出txt]
        // 只探测、不重登（重登会把 CampusGuardEnabled 临时关掉），用来核对状态判定与脚本路径解析。
        if (e.Args.Length >= 1 && e.Args[0].Equals("--net-dump", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                var s = Settings.Data;
                var campusBackup = s.CampusGuardEnabled;
                s.CampusGuardEnabled = false;   // 探测只读，不触发重登
                NetGuard.CheckNowAsync().GetAwaiter().GetResult();
                s.CampusGuardEnabled = campusBackup;

                var script = NetGuard.ResolveScript(s);
                var nodeOk = false;
                try
                {
                    var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("node", "--version")
                    {
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    if (p != null)
                    {
                        nodeOk = p.WaitForExit(3000) && p.ExitCode == 0;
                        p.StandardOutput.ReadToEnd();
                    }
                }
                catch { }

                sb.AppendLine("=== 网络守护探测 ===");
                sb.AppendLine("时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("状态: " + NetGuard.StateText);
                sb.AppendLine("说明: " + NetGuard.Detail);
                sb.AppendLine($"外网延迟: {(NetGuard.LatencyMs > 0 ? NetGuard.LatencyMs.ToString("F0") + " ms" : "—")}");
                sb.AppendLine("认证服务器: " + (string.IsNullOrWhiteSpace(s.CampusServer) ? "（没填）" : s.CampusServer) +
                              (NetGuard.CampusReachable ? " · 可达" : " · 不可达"));
                sb.AppendLine("登录脚本: " + (script ?? "（没找到）"));
                sb.AppendLine("node: " + (nodeOk ? "可用" : "不可用"));
                sb.AppendLine("守护间隔: " + Math.Max(10, s.NetGuardIntervalSec) + " 秒");
                sb.AppendLine("重登统计: 成功 " + NetGuard.ReloginOk + " / 失败 " + NetGuard.ReloginFail);
                sb.AppendLine("事件:");
                foreach (var ev in NetGuard.Events.Take(10))
                    sb.AppendLine($"  [{ev.At:HH:mm:ss}] {ev.Level}: {ev.Text}");

                var outFile = e.Args.Length >= 2 ? e.Args[1] : "";
                if (outFile.Length == 0) Console.WriteLine(sb.ToString());
                else
                {
                    File.WriteAllText(outFile, sb.ToString(), System.Text.Encoding.UTF8);
                    Console.WriteLine("written=" + outFile);
                }
                Environment.Exit(0);
            }
            catch (Exception ex)
            {
                Console.WriteLine("net-dump failed: " + ex.Message);
                Environment.Exit(1);
            }
        }

        // 性能页读数回归：--perf-dump [输出txt]
        // 不开窗口也能核对 CPU/内存/磁盘/网络/GPU 读到的到底是不是真值。
        if (e.Args.Length >= 1 && e.Args[0].Equals("--perf-dump", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var text = PerfPage.DumpInfo();
                var outFile = e.Args.Length >= 2 ? e.Args[1] : "";
                if (outFile.Length == 0)
                {
                    Console.WriteLine(text);
                }
                else
                {
                    File.WriteAllText(outFile, text, System.Text.Encoding.UTF8);
                    Console.WriteLine("written=" + outFile);
                }
                Environment.Exit(0);
            }
            catch (Exception ex)
            {
                Console.WriteLine("perf-dump failed: " + ex.Message);
                Environment.Exit(1);
            }
        }

        // 弹窗截图：--shot-ach <appid> <输出png>
        if (e.Args.Length >= 3 && e.Args[0].Equals("--shot-ach", StringComparison.OrdinalIgnoreCase))
        {
            var achAppId = long.TryParse(e.Args[1], out var aid) ? aid : 0;
            var shotOut = e.Args[2];
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                MainWindow? w = null;
                for (var i = 0; i < 60 && w == null; i++)
                {
                    await Task.Delay(250);
                    w = MainWindow as MainWindow;
                }
                await Task.Delay(1200);
                var game = LibraryService.LoadAll().FirstOrDefault(g => g.AppId == achAppId)
                           ?? new GameEntry { AppId = achAppId, Name = "appid " + achAppId };
                var dlg = new AchievementDialog(game, shotOut) { Owner = w };
                dlg.Show();
                await Task.Delay(6000);
                Environment.Exit(0);
            }));
        }

        // 挂机自检：--idle-test <appid> [输出txt]
        // 起一次游戏、等 15 秒确认进程真的在游戏目录里跑起来，然后把它关掉。
        if (e.Args.Length >= 2 && e.Args[0].Equals("--idle-test", StringComparison.OrdinalIgnoreCase))
        {
            var idleAppId = long.TryParse(e.Args[1], out var iid) ? iid : 0;
            var outPath = e.Args.Length > 2 && !e.Args[2].StartsWith("--", StringComparison.Ordinal)
                ? e.Args[2]
                : Path.Combine(AppPaths.Root, "idle-test.txt");
            Task.Run(() =>
            {
                SteamContext.Reload();
                var game = LibraryService.LoadAll().FirstOrDefault(g => g.AppId == idleAppId);
                var lines = new List<string>();
                if (game == null || string.IsNullOrEmpty(game.Path)) { File.WriteAllLines(outPath, new[] { "game=null" }); Environment.Exit(0); return; }
                lines.Add("game=" + game.Name + " path=" + game.Path);
                SteamContext.LaunchGame(idleAppId);
                Thread.Sleep(15000);
                var hit = new List<string>();
                foreach (var p in System.Diagnostics.Process.GetProcesses())
                {
                    try
                    {
                        var f = p.MainModule?.FileName ?? "";
                        if (f.StartsWith(game.Path, StringComparison.OrdinalIgnoreCase)) hit.Add(p.Id + ":" + p.ProcessName + ":" + f);
                    }
                    catch { }
                }
                lines.Add("alive=" + hit.Count);
                lines.AddRange(hit);
                foreach (var p in System.Diagnostics.Process.GetProcesses())
                {
                    try
                    {
                        var f = p.MainModule?.FileName ?? "";
                        if (f.StartsWith(game.Path, StringComparison.OrdinalIgnoreCase)) p.Kill(true);
                    }
                    catch { }
                }
                File.WriteAllLines(outPath, lines, System.Text.Encoding.UTF8);
                Environment.Exit(0);
            });
        }

        // 宣传图 / 回归验证用：--shot <页面key> <输出png> [--probe]
        // 例：SteamHelper.exe --shot boost "D:\shots\boost.png" --probe
        // 正常双击启动不带参数，走原来的流程，这段完全不执行。
        if (e.Args.Length >= 2 && e.Args[0].Equals("--shot", StringComparison.OrdinalIgnoreCase))
            _ = Task.Run(() => ShotModeAsync(e.Args));

        // 启动补数据放在这里：App.OnStartup 是确定会执行的入口（窗口里的某个方法不一定跑到）。
        // 先写一行 startup.log，「跑没跑」一眼可见。
        try
        {
            var logDir = Path.Combine(AppPaths.Root, "logs");
            Directory.CreateDirectory(logDir);
            File.AppendAllText(Path.Combine(logDir, "startup.log"),
                $"[{DateTime.Now:MM-dd HH:mm:ss}] OnStartup 结束，启动补数据开始" + Environment.NewLine, System.Text.Encoding.UTF8);
        }
        catch { }

        // 先显示加载窗，把游戏库预热好再进主界面：这样点「库」不会再有第一次的等待
        // 主窗口的 Loaded 之后再叠加加载窗（Application 本身没有 Loaded 事件）
        Dispatcher.BeginInvoke(new Action(() => _ = PreloadWithSplashAsync()),
            System.Windows.Threading.DispatcherPriority.ApplicationIdle);

        try { LibraryWatcher.Start(); } catch { }

        // 云存档冲突预警：本地比记录新的存档，多半是上次离线没同步
        _ = Task.Run(() =>
        {
            try
            {
                var risk = SteamHealth.CloudConflictRisk();
                if (risk.Count == 0) return;
                var tip = $"有 {risk.Count} 个游戏的本地存档比 Steam 云记录更新："
                          + string.Join("、", risk.Take(5))
                          + "。先联网启动一次这些游戏让 Steam 同步，别直接开新档。";
                Notifications.Add("云存档可能没同步", tip, "warn");
            }
            catch { }
        });
        _ = Task.Run(async () => { await StartupFetch.RunAsync(); });

        // 自动关掉 Steam 自己的「Steam 错误」弹窗（受限令牌写不进 Valve 键导致），
        // 每 2 秒扫一次，只发 WM_CLOSE，不杀进程。
        SteamErrorDialogKiller.Start();

        // 开机自启的任务里记的是 exe 的完整路径。换目录/换版本后路径会变，
        // 这里启动时按「当前 exe 路径」重写一次任务（/f 覆盖），保证计划任务永远指向正在运行的这份。
        try
        {
            if (App.Settings.Data.AutoStart)
                _ = Task.Run(() => AutoStartTask.Set(true));
        }
        catch { }

        // 管理员身份下顺手验证一次「无界面渲染能不能拿到点数页」（历史上这条一直失败，
        // 怀疑与权限有关）。结果写到 logs 目录的 admin-probe.log，不显示在界面上。
        _ = Task.Run(async () =>
        {
            try
            {
                if (!IsAdmin) return;
                var text = await Headless.RenderTextAsync("https://store.steampowered.com/points/shop/?l=schinese", 8000);
                var dir = Path.Combine(AppPaths.Root, "logs");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "admin-probe.log"),
                    $"管理员={IsAdmin} 可见文本长度={text?.Length ?? -1}{Environment.NewLine}{Environment.NewLine}" +
                    (string.IsNullOrEmpty(text) ? "(空)" : text.Substring(0, Math.Min(2000, text.Length))),
                    System.Text.Encoding.UTF8);
            }
            catch { }
        });
    }

    /// <summary>
    /// 处理「本进程只是被拉起来做一件事」的四条命令行：hosts 写入（两种传参）、注册表修复、开/关自启。
    /// 返回 true 表示已经处理完，调用方应当直接退出（绝不能继续走界面初始化）。
    /// </summary>
    private static bool TryRunHelper(string[] args, out int exitCode)
    {
        exitCode = 0;

        // 被提权进程调用：只写 hosts，然后退出，不创建任何窗口
        if (args.Length >= 2 && args[0] == "--hosts-task")
        {
            try { exitCode = HostsService.ExecuteTaskFile(args[1]); }
            catch (Exception ex) { LogCrash(ex); exitCode = 1; }
            return true;
        }

        if (args.Length >= 2 && args[0] == "--hosts-task-b64")
        {
            try { exitCode = HostsService.ExecuteTaskBase64(args[1]); }
            catch (Exception ex) { LogCrash(ex); exitCode = 1; }
            return true;
        }

        if (args.Contains("--registry-fix"))
        {
            try { exitCode = RegistryFix.Apply(); } catch (Exception ex) { LogCrash(ex); exitCode = 1; }
            return true;
        }

        if (args.Contains("--autostart-on"))
        {
            var ok = false;
            try { ok = AutoStart.SetLocal(true).ok; } catch (Exception ex) { LogCrash(ex); }
            exitCode = ok ? 0 : 1;
            return true;
        }

        if (args.Contains("--autostart-off"))
        {
            var ok = false;
            try { ok = AutoStart.SetLocal(false).ok; } catch (Exception ex) { LogCrash(ex); }
            exitCode = ok ? 0 : 1;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 结束残留的旧界面实例。只处理「与当前进程同一个 exe 路径」的进程：
    /// 同名不同路径的（另一份安装、别的账户的解包目录）一律不动，否则会把别人的实例杀掉。
    /// </summary>
    private static void KillOtherInstances()
    {
        try
        {
            var self = Environment.ProcessPath;
            if (string.IsNullOrEmpty(self)) return;

            foreach (var old in System.Diagnostics.Process.GetProcessesByName("SteamHelper"))
            {
                using (old)
                {
                    if (old.Id == Environment.ProcessId) continue;

                    string? path = null;
                    try { path = old.MainModule?.FileName; } catch { }
                    // 拿不到路径（权限不足）就不动它：宁可出现两个托盘，也不误杀
                    if (path == null || !string.Equals(path, self, StringComparison.OrdinalIgnoreCase)) continue;

                    try { old.Kill(); KilledOld++; } catch { }
                }
            }
        }
        catch { }
    }

    /// <summary>把参数原样拼回命令行时补引号（含空格/引号的参数不能被拆开）。</summary>
    private static string QuoteArg(string arg)
    {
        if (string.IsNullOrEmpty(arg)) return "\"\"";
        if (arg.IndexOf(' ') < 0 && arg.IndexOf('"') < 0) return arg;
        return "\"" + arg.Replace("\"", "\\\"") + "\"";
    }

    private static bool _exited;

    /// <summary>
    /// 唯一退出入口：无论从托盘、卸载、清数据还是「以管理员重启」走，都先做完整清理
    /// （托盘 / 热键 / 无界面浏览器 / 使用时长 / hosts 还原），再真正退出。
    /// 过去这些清理只在主窗口 OnClosing 的某一条分支里做，其余路径全部漏掉。
    /// </summary>
    public static void ExitApp(bool restore = true)
    {
        if (_exited) return;
        _exited = true;

        ForceExit = true;
        IsShuttingDown = true;

        try { Tray.Dispose(); } catch { }
        try { HotKeys.Detach(); } catch { }
        try { SteamErrorDialogKiller.Stop(); } catch { }
        try { Headless.Shutdown(); } catch { }
        try { SaveUsage(); } catch { }
        if (restore) { try { RestoreOnExit(); } catch { } }

        try { Application.Current?.Shutdown(); } catch { }
    }

    /// <summary>正在退出：这时候再弹框只会变成"退出后报错"。</summary>
    public static bool IsShuttingDown;

    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash(e.Exception);
        e.Handled = true;

        // 关闭过程中、以及"取消/关闭窗口"这类异常，只记日志不打扰用户
        if (IsShuttingDown) return;
        if (e.Exception is OperationCanceledException) return;
        if (e.Exception is TaskCanceledException) return;

        var msg = e.Exception.Message;
        if (string.IsNullOrWhiteSpace(msg))
            msg = $"{e.Exception.GetType().Name}（细节已写进 crash.log）";

        try
        {
            MessageBox.Show(msg, "SteamHelper 出错了", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch
        {
            // 连弹框都失败就不再纠缠
        }
    }
    private static bool IsAdministrator()
    {
        using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(id)
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    /// <summary>页面级异常：写进 crash.log，带上所在方法名。</summary>
    /// <summary>最后一次用户操作（给崩溃日志补上下文）。</summary>
    public static string LastAction { get; private set; } = "(刚启动)";

    /// <summary>关键动作前打点：崩溃时日志里能看出「他当时在做什么」。</summary>
    public static void Note(string action)
    {
        try { LastAction = $"{DateTime.Now:HH:mm:ss} {action}"; } catch { }
    }

    public static void LogError(Exception ex, string where)
    {
        LogCrash(new Exception($"[{where}] {ex.GetType().Name}: {ex.Message}", ex));
    }

    private static void LogCrash(Exception? ex)
    {
        try
        {
            var dir = Path.Combine(AppPaths.Root, "logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] 最后操作：{LastAction}\r\n{ex}\r\n");
        }
        catch
        {
            // 日志失败不掩盖原始异常
        }
    }

    /// <summary>当前进程是否以管理员身份运行（决定能不能直接写 Program Files 下的 Steam 文件）。</summary>
    public static bool IsAdmin { get; } =
        new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    /// <summary>
    /// 主窗口起来之后叠加一个加载窗做预热（游戏库、封面缓存）。
    /// 注意：不再「先加载再建窗口」——那条路会让主窗口的初始化时机错位，出现过整个程序无响应。
    /// </summary>
    private async Task PreloadWithSplashAsync()
    {
        SplashWindow? splash = null;
        try
        {
            // 等主窗口真的显示出来
            for (var i = 0; i < 40 && MainWindow == null; i++) await Task.Delay(50);
            if (MainWindow == null) return;

            splash = new SplashWindow();
            splash.Show();
            splash.SetProgress(10, "正在预热游戏库…", "只这一次，之后都走缓存");

            var load = Task.Run(() => LibraryService.LoadAll());
            var done = await Task.WhenAny(load, Task.Delay(8000));   // 最多等 8 秒，绝不把界面卡住
            if (done == load)
            {
                var games = load.Result;
                var n = games.Count;
                // 每天第一次启动就把「每游戏累计时长」记一笔：周报的「本周新增」依赖这条基线
                try { PlaytimeHistory.RecordToday(games); } catch { }
                splash.SetProgress(100, $"游戏库已就绪（{n} 个）");
            }
            else
            {
                splash.SetProgress(100, "游戏库在后台继续读取…");
            }

            await Task.Delay(200);
        }
        catch (Exception ex) { LogError(ex, "App.Preload"); }
        finally { try { splash?.Close(); } catch { } }
    }

    /// <summary>
    /// 宣传图模式：等主窗口起来 → （可选）先跑一轮加速探测 → 切到指定页 → 自我截图 → 退出。
    /// 只由 `--shot` 触发；不写 hosts、不改设置，纯粹为了出图与回归取证。
    /// </summary>
    private static async Task ShotModeAsync(string[] args)
    {
        try
        {
            var page = args.Length > 1 ? args[1] : "boost";
            var outPath = args.Length > 2 && !args[2].StartsWith("--", StringComparison.Ordinal)
                ? args[2]
                : Path.Combine(AppPaths.Root, "shots", "shot.png");
            var doProbe = args.Any(a => a.Equals("--probe", StringComparison.OrdinalIgnoreCase));

            MainWindow? win = null;
            for (var i = 0; i < 80 && win == null; i++)
            {
                await Task.Delay(250);
                // Application.MainWindow 有线程亲和：后台线程直接读会抛 InvalidOperationException，
                // 必须编组到 UI 线程去取（以前这里没编组，--shot 一跑就把异常吞进 crash.log）
                win = await Current.Dispatcher.InvokeAsync(() => Current.MainWindow as MainWindow);
            }

            if (win == null) { Environment.Exit(2); return; }

            await Task.Delay(1200);   // 等加载窗收起

            if (doProbe)
            {
                var keys = Settings.Data.AccelGroups.Count > 0
                    ? Settings.Data.AccelGroups
                    : AccelTargets.Groups.Where(g => g.DefaultOn).Select(g => g.Key).ToList();

                var (decisions, cdn) = await AccelService.ProbeAsync(keys).ConfigureAwait(false);
                AccelService.SaveSnapshot(decisions, AccelPlanner.ToHostsLines(decisions, cdn));
            }

            await win.Dispatcher.InvokeAsync(() =>
            {
                if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
                win.NavTo(page);
            });
            // 库存页等用的是官方接口（已购 / 两周时长），2.2 秒经常还没回来，截图会抓到「正在同步」；
            // 这里给足 6 秒，只影响 --shot，不影响正常启动。
            await Task.Delay(6000);

            await win.Dispatcher.InvokeAsync(() => win.CaptureTo(outPath));

            File.AppendAllText(Path.Combine(Path.GetDirectoryName(outPath) ?? ".", "shot.log"),
                $"[{DateTime.Now:HH:mm:ss}] ok page={page} -> {outPath}{Environment.NewLine}",
                System.Text.Encoding.UTF8);
        }
        catch (Exception ex)
        {
            LogError(ex, "App.ShotMode");
        }
        finally
        {
            await Task.Delay(300);
            Environment.Exit(0);
        }
    }
}
