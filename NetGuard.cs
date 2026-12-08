using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows.Threading;

namespace SteamHelper;

public enum NetState { Unknown, Online, Offline, CampusLost }

public sealed class GuardEvent
{
    public DateTime At { get; init; } = DateTime.Now;
    public string Level { get; init; } = "info";   // info | ok | warn | error
    public string Text { get; init; } = "";
}

/// <summary>
/// 网络守护（9.7.2）：后台周期探测「外网能不能通」「校园网认证服务器通不通」，
/// 状态一变就记一条事件并通知界面；开了校园网守护时，外网断而门户通 = 掉认证，
/// 自动调用 08-campus-net 的 srun_login.js 重登（只登录、从不 logout）。
/// </summary>
public static class NetGuard
{
    private const int MAX_EVENTS = 60;
    private static readonly List<GuardEvent> _events = new();

    public static NetState State { get; private set; } = NetState.Unknown;
    public static string Detail { get; private set; } = "还没探测过";
    public static double LatencyMs { get; private set; }
    public static bool CampusReachable { get; private set; }
    public static DateTime LastCheckAt { get; private set; }
    public static DateTime LastChangeAt { get; private set; } = DateTime.Now;
    public static int ReloginOk { get; private set; }
    public static int ReloginFail { get; private set; }
    public static string LastReloginText { get; private set; } = "还没有尝试过";
    public static DateTime LastReloginAt { get; private set; }
    public static bool ReloginBusy { get; private set; }

    /// <summary>状态变化（旧状态, 新状态, 说明）。在后台线程触发，订阅方自己切回 UI。</summary>
    public static event Action<NetState, NetState, string>? Changed;
    /// <summary>每探测一次触发（成功率与延迟）。</summary>
    public static event Action? Probed;

    private static DispatcherTimer? _timer;
    private static int _busy;
    private static DateTime _cooldownUntil = DateTime.MinValue;
    private static readonly object _lock = new();

    public static bool Running => _timer != null;

    public static IReadOnlyList<GuardEvent> Events
    {
        get { lock (_lock) return _events.ToArray(); }
    }

    public static string StateText => State switch
    {
        NetState.Online => "在线",
        NetState.Offline => "离线",
        NetState.CampusLost => "掉认证",
        _ => "未知"
    };

    public static string StateColor => State switch
    {
        NetState.Online => "ok",
        NetState.Offline => "error",
        NetState.CampusLost => "warn",
        _ => "info"
    };

    public static void Start()
    {
        if (_timer != null) return;
        var sec = Math.Max(10, App.Settings.Data.NetGuardIntervalSec);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(sec) };
        _timer.Tick += (_, _) => _ = CheckNowAsync();
        _timer.Start();
        _ = CheckNowAsync();
        AddEvent("ok", $"网络守护已启动，每 {sec} 秒探测一次");
    }

    public static void Stop()
    {
        _timer?.Stop();
        _timer = null;
        AddEvent("info", "网络守护已停止");
    }

    /// <summary>周期或手动触发一次探测。已有探测在跑时直接返回。</summary>
    public static async Task CheckNowAsync()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            var s = App.Settings.Data;
            var (ext, ms) = await ProbeTcpAsync("api.steampowered.com", 443, 3000);
            LatencyMs = ms;
            CampusReachable = false;
            if (!string.IsNullOrWhiteSpace(s.CampusServer))
                (CampusReachable, _) = await ProbeTcpAsync(s.CampusServer, 80, 2000);

            var next = ext ? NetState.Online
                : (s.CampusGuardEnabled && CampusReachable ? NetState.CampusLost : NetState.Offline);
            LastCheckAt = DateTime.Now;

            var detail = ext
                ? $"外网通，{ms:F0} ms"
                : (s.CampusGuardEnabled && CampusReachable
                    ? $"外网不通，但认证服务器 {s.CampusServer} 可达 —— 像是掉认证了"
                    : (CampusReachable ? "外网不通，认证服务器可达" : "外网与认证服务器都不通"));

            var prev = State;
            State = next;
            Detail = detail;
            if (prev != next && prev != NetState.Unknown)
            {
                LastChangeAt = DateTime.Now;
                AddEvent(next == NetState.Online ? "ok" : "warn", $"网络状态：{StateName(prev)} → {StateName(next)}（{detail}）");
                Changed?.Invoke(prev, next, detail);
            }

            if (next == NetState.CampusLost && s.CampusGuardEnabled && DateTime.Now >= _cooldownUntil)
                _ = Task.Run(ReloginAsync);
            else if (next == NetState.Online && prev == NetState.CampusLost)
                AddEvent("ok", "外网已恢复（可能是重登生效，也可能是自己好了）");

            Probed?.Invoke();
        }
        catch (Exception ex)
        {
            AddEvent("error", "探测出错：" + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private static string StateName(NetState s) => s switch
    {
        NetState.Online => "在线",
        NetState.Offline => "离线",
        NetState.CampusLost => "掉认证",
        _ => "未知"
    };

    private static async Task<(bool ok, double ms)> ProbeTcpAsync(string host, int port, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var client = new TcpClient();
            var task = client.ConnectAsync(host, port);
            var done = await Task.WhenAny(task, Task.Delay(timeoutMs));
            sw.Stop();
            if (done != task || !client.Connected) return (false, 0);
            return (true, sw.Elapsed.TotalMilliseconds);
        }
        catch
        {
            return (false, 0);
        }
    }

    /// <summary>
    /// 调校园网登录脚本。成功判据是脚本输出里出现「在线 / 成功 / online」之一，
    /// 不猜退出码（node 脚本成功时也可能是 0 但没真连上）。
    /// </summary>
    public static async Task<bool> ReloginAsync()
    {
        if (ReloginBusy) return false;
        var s = App.Settings.Data;
        if (string.IsNullOrWhiteSpace(s.CampusUser) || string.IsNullOrWhiteSpace(s.CampusPass))
        {
            LastReloginText = "没配账号或密码，先在这一页填好再开守护";
            AddEvent("warn", LastReloginText);
            _cooldownUntil = DateTime.Now.AddMinutes(10);
            return false;
        }

        ReloginBusy = true;
        AddEvent("info", $"开始重登校园网（{s.CampusUser}）…");
        LastReloginAt = DateTime.Now;
        try
        {
            var script = ResolveScript(s);
            if (script == null)
            {
                LastReloginText = "找不到 srun_login.js：在这一页填脚本路径，或把 08-campus-net/tools 放到程序目录的 campus 下";
                AddEvent("error", LastReloginText);
                ReloginFail++;
                _cooldownUntil = DateTime.Now.AddMinutes(Math.Max(1, s.CampusRetryMinutes));
                return false;
            }

            var node = string.IsNullOrWhiteSpace(s.CampusNode) ? "node" : s.CampusNode;
            var psi = new ProcessStartInfo(node)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(script) ?? Environment.CurrentDirectory
            };
            psi.ArgumentList.Add(script);
            psi.ArgumentList.Add("--user");
            psi.ArgumentList.Add(s.CampusUser);
            psi.ArgumentList.Add("--pass");
            psi.ArgumentList.Add(s.CampusPass);

            using var p = Process.Start(psi);
            if (p == null)
            {
                LastReloginText = "启动 node 失败（是不是没装 Node，或者路径填错了）";
                AddEvent("error", LastReloginText);
                ReloginFail++;
                _cooldownUntil = DateTime.Now.AddMinutes(Math.Max(1, s.CampusRetryMinutes));
                return false;
            }

            var stdout = await ReadAllWithTimeoutAsync(p.StandardOutput, 20000);
            var stderr = await ReadAllWithTimeoutAsync(p.StandardError, 2000);
            p.WaitForExit(3000);

            var text = (stdout + " " + stderr).Trim();
            var ok = text.Contains("在线") || text.Contains("成功") || text.Contains("online", StringComparison.OrdinalIgnoreCase);
            if (ok)
            {
                ReloginOk++;
                LastReloginText = "重登成功：" + FirstLine(text, 80);
                AddEvent("ok", LastReloginText);
                _cooldownUntil = DateTime.MinValue;
                LastChangeAt = DateTime.Now;
                // 立刻复测一次，把状态从「掉认证」拉回「在线」
                await Task.Delay(1200);
                await CheckNowAsync();
                return true;
            }

            ReloginFail++;
            LastReloginText = "重登没成功：" + FirstLine(text, 120);
            AddEvent("error", LastReloginText);
            _cooldownUntil = DateTime.Now.AddMinutes(Math.Max(1, s.CampusRetryMinutes));
            return false;
        }
        catch (Exception ex)
        {
            ReloginFail++;
            LastReloginText = "重登出错：" + ex.Message;
            AddEvent("error", LastReloginText);
            _cooldownUntil = DateTime.Now.AddMinutes(Math.Max(1, s.CampusRetryMinutes));
            return false;
        }
        finally
        {
            ReloginBusy = false;
        }
    }

    /// <summary>找 srun_login.js：先看设置，再在程序目录的 tools/ campus/ 与开发树的 08-campus-net/tools 里找。</summary>
    public static string? ResolveScript(AppSettings s)
    {
        if (!string.IsNullOrWhiteSpace(s.CampusScript) && File.Exists(s.CampusScript)) return s.CampusScript;

        var dir = AppContext.BaseDirectory;
        var candidates = new List<string>();
        foreach (var sub in new[] { "tools", "campus", "campus-net" })
            candidates.Add(Path.Combine(dir, sub, "srun_login.js"));
        // 开发/绿色版：程序目录往上一两级就是项目根
        var probe = new DirectoryInfo(dir);
        for (int i = 0; i < 4 && probe != null; i++)
        {
            candidates.Add(Path.Combine(probe.FullName, "08-campus-net", "tools", "srun_login.js"));
            candidates.Add(Path.Combine(probe.FullName, "tools", "srun_login.js"));
            probe = probe.Parent;
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    private static async Task<string> ReadAllWithTimeoutAsync(StreamReader reader, int ms)
    {
        var task = reader.ReadToEndAsync();
        var done = await Task.WhenAny(task, Task.Delay(ms));
        return done == task ? (task.Result ?? "") : "";
    }

    private static string FirstLine(string text, int max)
    {
        var line = text.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.Length > 0) ?? "";
        return line.Length > max ? line[..max] + "…" : line;
    }

    /// <summary>记录一条事件（环形 60 条），供网络守护页显示。</summary>
    public static void AddEvent(string level, string text)
    {
        lock (_lock)
        {
            _events.Insert(0, new GuardEvent { Level = level, Text = text });
            while (_events.Count > MAX_EVENTS) _events.RemoveAt(_events.Count - 1);
        }
    }

    /// <summary>本机是否有活动网卡（不分有线无线）。</summary>
    public static bool HasAnyNic()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Any(n => n.OperationalStatus == OperationalStatus.Up &&
                          n.NetworkInterfaceType != NetworkInterfaceType.Loopback);
        }
        catch { return false; }
    }
}
