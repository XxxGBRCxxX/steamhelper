using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SteamHelper;

public class IpProbe
{
    public string Ip { get; set; } = "";
    public bool Alive { get; set; }
    public int Status { get; set; }
    public long RttMs { get; set; }
}

public class HostProbe
{
    public string Host { get; set; } = "";
    public string Source { get; set; } = "";     // 服务器列表 / 日志跳转 / 内置候选
    public List<IpProbe> Ips { get; set; } = new();
    public string? PinTo { get; set; }
    public bool Block => PinTo == "0.0.0.0";
    public string Summary => Ips.Count == 0 ? "解析失败"
        : PinTo == null ? $"全部可用（{Ips.Count(p => p.Alive)}/{Ips.Count}）"
        : Block ? $"全部不可用（0/{Ips.Count}），已屏蔽"
        : $"钉住 {PinTo}（{Ips.Count(p => p.Alive)}/{Ips.Count} 可用）";
}

public static class CdnProbe
{
    private static readonly string[] KnownHosts =
    {
        "st.dl.eccdnx.com", "dl.steam.clngaa.com", "xz.pphimalayanrt.com",
        "gstore.val.manlaxy.com", "gstore.val.smogfly.com", "dl.file.cyngaa.com",
        "dl1.steam.clngaa.com", "dl.steamchina.com"
    };

    public static async Task<List<HostProbe>> RunAsync(IProgress<string>? progress = null)
    {
        var hosts = new List<(string host, string source)>();

        try
        {
            var cell = SteamContext.CellId;
            var json = await Http.GetStringAsync(
                $"https://api.steampowered.com/IContentServerDirectoryService/GetServersForSteamPipe/v1/?cell_id={cell}&max_servers=20",
                TimeSpan.FromSeconds(8));
            if (json != null)
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("response", out var resp) &&
                    resp.TryGetProperty("servers", out var servers) &&
                    servers.ValueKind == JsonValueKind.Array)
                {
                    foreach (var s in servers.EnumerateArray())
                    {
                        var h = s.TryGetProperty("host", out var hv) ? hv.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(h) && !hosts.Any(x => x.host == h))
                            hosts.Add((h!, "Steam 服务器列表"));
                    }
                }
            }
        }
        catch
        {
            // 节点列表拿不到时只用日志与内置候选
        }

        foreach (var h in ExtractLogHosts())
            if (!hosts.Any(x => x.host == h)) hosts.Add((h, "日志里的跳转目标"));

        foreach (var h in KnownHosts)
            if (!hosts.Any(x => x.host == h)) hosts.Add((h, "内置候选"));

        var results = new List<HostProbe>();
        foreach (var (host, source) in hosts)
        {
            progress?.Report($"探测 {host} …");
            var probe = new HostProbe { Host = host, Source = source };
            try
            {
                var addresses = await Dns.GetHostAddressesAsync(host);
                var v4 = addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Distinct().ToList();
                var tasks = v4.Select(ip => ProbeIpAsync(host, ip));
                var done = await Task.WhenAll(tasks);
                probe.Ips.AddRange(done.OrderBy(p => p.RttMs));
            }
            catch
            {
                // DNS 失败即视为该域名不可用
            }

            var alive = probe.Ips.Where(p => p.Alive).OrderBy(p => p.RttMs).ToList();
            if (probe.Ips.Count == 0) probe.PinTo = null;
            else if (alive.Count == 0) probe.PinTo = "0.0.0.0";
            else if (alive.Count < probe.Ips.Count) probe.PinTo = alive[0].Ip;
            else probe.PinTo = null;

            results.Add(probe);
        }

        progress?.Report("探测完成");
        return results;
    }

    private static async Task<IpProbe> ProbeIpAsync(string host, IPAddress ip)
    {
        var result = new IpProbe { Ip = ip.ToString() };
        var sw = Stopwatch.StartNew();
        try
        {
            var handler = new SocketsHttpHandler
            {
                ConnectTimeout = TimeSpan.FromSeconds(4),
                ConnectCallback = async (ctx, ct) =>
                {
                    var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    await socket.ConnectAsync(new IPEndPoint(ip, ctx.DnsEndPoint.Port), ct);
                    return new NetworkStream(socket, true);
                }
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(6) };
            using var resp = await client.GetAsync($"http://{host}/depot/1/chunk/steamhelper-probe",
                HttpCompletionOption.ResponseHeadersRead);
            result.Alive = true;
            result.Status = (int)resp.StatusCode;
        }
        catch
        {
            result.Alive = false;
        }
        result.RttMs = sw.ElapsedMilliseconds;
        return result;
    }

    private static List<string> ExtractLogHosts()
    {
        var list = new List<string>();
        try
        {
            var log = Path.Combine(SteamContext.SteamPath, "logs", "content_log.txt");
            if (!File.Exists(log)) return list;

            using var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            var text = reader.ReadToEnd();

            foreach (Match m in Regex.Matches(text, @"https?://([a-z0-9.\-]+)/depot/"))
            {
                var h = m.Groups[1].Value.ToLowerInvariant();
                if (h.Contains("steampowered") || h.Contains("steamstatic") || h.Contains("steamcommunity")) continue;
                if (!list.Contains(h)) list.Add(h);
            }
        }
        catch
        {
            // 日志读不到就只探测已知域名
        }
        return list;
    }
}

public static class HostsService
{
    public static string HostsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "drivers", "etc", "hosts");

    private const string Begin = "# >>> SteamHelper >>>";
    private const string End = "# <<< SteamHelper <<<";

    public static bool IsElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public static bool HasBlock()
    {
        try
        {
            return File.Exists(HostsPath) && File.ReadAllText(HostsPath).Contains(Begin);
        }
        catch
        {
            return false;
        }
    }

    public static string Backup()
    {
        AppPaths.Ensure();
        var target = Path.Combine(AppPaths.HostsBackupDir, $"hosts-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        File.Copy(HostsPath, target, true);
        var original = Path.Combine(AppPaths.HostsBackupDir, "hosts.original.txt");
        if (!File.Exists(original)) File.Copy(HostsPath, original, true);
        return target;
    }

    public static void Apply(IEnumerable<HostProbe> probes, string? extra = null)
    {
        var lines = probes.Where(p => p.PinTo != null).Select(p => $"{p.PinTo} {p.Host}").ToList();
        // extra 参数历史上就没实现过（原函数体里只写了 `if (!string.IsNullOrEmpty(extra)) return;`），
        // 保留签名只为兼容调用方，参数不参与写入。
        WriteBlock(lines);
    }

    public static void ApplyRaw(IEnumerable<string> lines)
        => WriteBlock(lines.ToList());

    private static void WriteBlock(List<string> entries)
    {
        var text = File.ReadAllText(HostsPath);
        var sb = new StringBuilder();
        bool skipping = false;
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.Trim().StartsWith(Begin, StringComparison.Ordinal)) { skipping = true; continue; }
            if (line.Trim().StartsWith(End, StringComparison.Ordinal)) { skipping = false; continue; }
            if (!skipping) sb.Append(line).Append('\n');
        }

        var body = sb.ToString().TrimEnd('\n');
        if (entries.Count > 0)
        {
            body += "\n" + Begin + "\n" + string.Join("\n", entries) + "\n" + End + "\n";
        }
        else body += "\n";

        WriteHostsAtomic(body);
        FlushDns();
    }

    /// <summary>
    /// 先写同目录临时文件再替换：hosts 是所有程序都读的系统文件，
    /// 过去直接覆盖写，写到一半断电/被杀就留下半份 hosts（系统级故障）。
    /// </summary>
    private static void WriteHostsAtomic(string body)
    {
        var encoding = new UTF8Encoding(false);
        var tmp = HostsPath + ".steamhelper.tmp";
        try
        {
            File.WriteAllText(tmp, body, encoding);
            try
            {
                File.Replace(tmp, HostsPath, null, true);
            }
            catch
            {
                // Replace 在个别机器上会被占用拒绝，退回「复制内容」的写法（至少正文已经完整生成）
                File.WriteAllText(HostsPath, body, encoding);
                try { File.Delete(tmp); } catch { }
            }
        }
        catch
        {
            // 临时文件都写不了就直接写正文（最后手段）
            File.WriteAllText(HostsPath, body, encoding);
        }
    }

    public static void Restore()
    {
        var text = File.ReadAllText(HostsPath);
        var sb = new StringBuilder();
        bool skipping = false;
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.Trim().StartsWith(Begin, StringComparison.Ordinal)) { skipping = true; continue; }
            if (line.Trim().StartsWith(End, StringComparison.Ordinal)) { skipping = false; continue; }
            if (!skipping) sb.Append(line).Append('\n');
        }
        WriteHostsAtomic(sb.ToString().TrimEnd('\n') + "\n");
        FlushDns();
    }

    public static void FlushDns()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "ipconfig.exe",
                Arguments = "/flushdns",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true
            });
            p?.WaitForExit(4000);
        }
        catch
        {
            // 刷新失败时下一分钟系统也会过期
        }
    }

    /// <summary>需要管理员时把自己以 runas 重新拉起，执行一次性写 hosts。</summary>
    public static int RunElevated(string mode, IEnumerable<string> lines)
    {
        var list = lines.ToList();

        // 本进程已经是管理员时直接写，别再套一层 runas（嵌套提权容易失败）
        if (IsElevated)
        {
            try
            {
                if (mode == "apply") ApplyRaw(list);
                else if (mode == "restore") Restore();
                else return 3;
                return 0;
            }
            catch
            {
                return 1;
            }
        }

        var json = JsonSerializer.Serialize(new HostsTask { Mode = mode, Lines = list });
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));

        try
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("拿不到自身路径");
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"--hosts-task-b64 {b64}",
                UseShellExecute = true,
                Verb = "runas"
            };
            using var p = Process.Start(psi);
            if (p == null) return -1;

            // UAC 弹窗可能一直没人点，别无限等
            if (!p.WaitForExit(90000))
            {
                try { p.Kill(); } catch { /* 忽略 */ }
                return -2;
            }
            return p.ExitCode;
        }
        catch
        {
            return -1;
        }
    }

    public static int ExecuteTaskBase64(string base64)
    {
        try
        {
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
            var task = JsonSerializer.Deserialize<HostsTask>(json);
            if (task == null) return 2;
            if (task.Mode == "apply") ApplyRaw(task.Lines);
            else if (task.Mode == "restore") Restore();
            else return 3;
            return 0;
        }
        catch
        {
            return 1;
        }
    }

    /// <summary>被提权进程调用：执行任务并退出。</summary>
    public static int ExecuteTaskFile(string path)
    {
        try
        {
            var task = JsonSerializer.Deserialize<HostsTask>(File.ReadAllText(path));
            if (task == null) return 2;
            if (task.Mode == "apply") ApplyRaw(task.Lines);
            else if (task.Mode == "restore") Restore();
            else return 3;
            return 0;
        }
        catch
        {
            return 1;
        }
    }

    private class HostsTask
    {
        public string Mode { get; set; } = "apply";
        public List<string> Lines { get; set; } = new();
    }
}
