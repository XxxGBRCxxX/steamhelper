using System.Collections.Concurrent;

namespace SteamHelper.Accel;

public sealed class AccelDecision
{
    public AccelGroup Group { get; init; } = new();
    public AccelHost Host { get; init; } = new();
    public string? ChosenIp { get; set; }
    public ProbeResult? Best { get; set; }
    public List<ProbeResult> Candidates { get; } = new();
    public List<DohIp> Resolved { get; } = new();

    public bool Ok => ChosenIp != null;
    public bool Slow => Best is { Ok: true } && Best.Score > 900;

    public string StatusText
    {
        get
        {
            if (Candidates.Count == 0) return "解析不到地址，保持系统 DNS";
            if (!Ok) return $"候选 {Candidates.Count} 个全部握不上手，保持系统 DNS";
            var tail = Slow ? "（偏慢，但比其它候选好）" : "";
            return $"→ {ChosenIp}　{Best!.LatencyText}{Best.CertHint}{tail}";
        }
    }
}

public sealed record AccelProgress(string Text, int Done, int Total)
{
    public int Percent => Total <= 0 ? 0 : Math.Clamp(Done * 100 / Total, 0, 100);
}

/// <summary>
/// 「先解析、再实测、最后挑最快」的编排层。
///
/// 算法要点（参考 Watt Toolkit 的测速选优，但只做 hosts 层）：
///  1. 每个域名并发拿 DoH 候选 + 系统 DNS 候选，去重、剔掉私有地址；
///  2. 每个（域名, IP）用 SNI=域名 做 TCP + TLS（可选 HTTP 首字节）三段计时，两轮取小；
///  3. 同一分组内，如果某个域名候选不足 2 个，把同组其它域名已测通的 IP 借过来当候选
///     （GitHub 的多个子域常年共用同一批 Fastly/Edge IP，这样能救「DoH 只给一个地址」）；
///  4. 组内按分数排序取最优；全部失败就明确标记「保持系统 DNS」，不写坏映射。
/// </summary>
public static class AccelPlanner
{
    private const int HostParallel = 6;
    private const int IpParallel = 12;

    public static async Task<List<AccelDecision>> PlanAsync(
        IReadOnlyList<(AccelGroup Group, AccelHost Host)> targets,
        IProgress<AccelProgress>? progress = null,
        CancellationToken ct = default)
    {
        var decisions = targets
            .Select(t => new AccelDecision { Group = t.Group, Host = t.Host })
            .ToList();

        var total = decisions.Count;
        var done = 0;
        void Report(string text) => progress?.Report(new AccelProgress(text, Volatile.Read(ref done), total));

        // ── 第一步：解析 ──
        Report("解析候选地址…");
        var hostGate = new SemaphoreSlim(HostParallel);
        await Task.WhenAll(decisions.Select(async d =>
        {
            await hostGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var ips = await DohResolver.ResolveAsync(d.Host.Host, null, ct).ConfigureAwait(false);
                lock (d.Resolved) d.Resolved.AddRange(ips);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { }
            finally { hostGate.Release(); }
        })).ConfigureAwait(false);

        // ── 第二步：探测（IP 级并发闸）──
        var ipGate = new SemaphoreSlim(IpParallel);
        var probed = new ConcurrentDictionary<string, ProbeResult>(StringComparer.OrdinalIgnoreCase);

        async Task<ProbeResult?> TryProbeAsync(AccelDecision d, string ip)
        {
            var key = d.Host.Host + "|" + ip;
            if (probed.TryGetValue(key, out var cached)) return cached;

            await ipGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var r = await SniProbe.MeasureAsync(d.Host.Host, ip, d.Host.ProbeHttp, d.Host.HttpPath, ct)
                    .ConfigureAwait(false);
                probed[key] = r;
                return r;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { return null; }
            finally { ipGate.Release(); }
        }

        foreach (var group in decisions.GroupBy(d => d.Group.Key))
        {
            var groupDecisions = group.ToList();

            foreach (var d in groupDecisions)
            {
                ct.ThrowIfCancellationRequested();

                // 可信度高的排前面（3 个 DoH 端点一致 > 1 个端点 > 系统 DNS），最多测 6 个候选
                var candidates = d.Resolved
                    .OrderByDescending(r => r.Hits)
                    .Select(r => r.Ip)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(6)
                    .ToList();

                foreach (var ip in candidates)
                {
                    var r = await TryProbeAsync(d, ip).ConfigureAwait(false);
                    if (r != null) d.Candidates.Add(r);
                }

                // 候选不够时，借同组已测通的 IP（同 IP 多域名是 CDN 的常态）
                if (d.Candidates.Count(r => r.Ok) < 2)
                {
                    var borrowed = groupDecisions
                        .Where(o => !ReferenceEquals(o, d))
                        .SelectMany(o => o.Candidates.Where(r => r.Ok).Select(r => r.Ip))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Where(ip => !candidates.Contains(ip, StringComparer.OrdinalIgnoreCase))
                        .Take(3)
                        .ToList();

                    foreach (var ip in borrowed)
                    {
                        var r = await TryProbeAsync(d, ip).ConfigureAwait(false);
                        if (r != null) d.Candidates.Add(r);
                    }
                }

                var best = d.Candidates.Where(r => r.Ok).OrderBy(r => r.Score).FirstOrDefault();
                d.Best = best;
                d.ChosenIp = best?.Ip;

                Interlocked.Increment(ref done);
                Report($"{d.Host.Host}：{(best == null ? "全部不通" : best.LatencyText)}");
            }
        }

        Report("探测完成");
        return decisions;
    }

    /// <summary>
    /// 把决策合并成 hosts 行：同一个 IP 的多个域名挤在一行（Windows hosts 支持），
    /// 条目更少、也更容易让人一眼看出「这几个域名去了同一个节点」。
    /// </summary>
    public static List<string> ToHostsLines(IEnumerable<AccelDecision> decisions, IEnumerable<string>? extraLines = null)
    {
        var byIp = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var extraHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (extraLines != null)
        {
            foreach (var line in extraLines)
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length < 2) continue;
                var ip = parts[0];
                if (!byIp.TryGetValue(ip, out var list)) byIp[ip] = list = new List<string>();
                foreach (var h in parts.Skip(1))
                {
                    if (extraHosts.Add(h) && !list.Contains(h, StringComparer.OrdinalIgnoreCase)) list.Add(h);
                }
            }
        }

        foreach (var d in decisions)
        {
            if (!d.Ok) continue;
            if (extraHosts.Contains(d.Host.Host)) continue;
            var ip = d.ChosenIp!;
            if (!byIp.TryGetValue(ip, out var list)) byIp[ip] = list = new List<string>();
            if (!list.Contains(d.Host.Host, StringComparer.OrdinalIgnoreCase)) list.Add(d.Host.Host);
        }

        return byIp
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => kv.Key + " " + string.Join(" ", kv.Value))
            .ToList();
    }
}
