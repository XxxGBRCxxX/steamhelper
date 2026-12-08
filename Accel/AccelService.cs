using System.IO;
using System.Text.Json;

namespace SteamHelper.Accel;

/// <summary>
/// 加速编排：探测 → 生成 hosts 行 → 提权写入 → 记录结果。
///
/// 与旧的「只优化下载链路」是同一套 hosts 块（HostsService 的 >>> SteamHelper >>> 段），
/// 所以两边的条目必须一起写：谁都不能把对方的映射覆盖掉。这里把
///   · CdnProbe 的下载服务器结果（PinTo 行）
///   · AccelPlanner 的商店/社区/GitHub 结果
/// 合并成一份再交给 HostsService。
/// </summary>
public static class AccelService
{
    public sealed record ApplyResult(bool Written, int HostsCount, int Lines, string Message);

    private static string LastFile => Path.Combine(AppPaths.Root, "accel-last.json");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public static async Task<(List<AccelDecision> Decisions, List<string> CdnLines)> ProbeAsync(
        IEnumerable<string> groupKeys,
        IProgress<AccelProgress>? progress = null,
        CancellationToken ct = default)
    {
        var keys = new HashSet<string>(groupKeys, StringComparer.OrdinalIgnoreCase);
        var targets = AccelTargets.Flatten(keys);

        var decisions = targets.Count == 0
            ? new List<AccelDecision>()
            : await AccelPlanner.PlanAsync(targets, progress, ct).ConfigureAwait(false);

        var cdnLines = new List<string>();
        if (keys.Contains("steam-download"))
        {
            var textProgress = new Progress<string>(s => progress?.Report(new AccelProgress(s, 0, 0)));
            var probes = await CdnProbe.RunAsync(textProgress).ConfigureAwait(false);
            cdnLines = probes.Where(p => p.PinTo != null).Select(p => $"{p.PinTo} {p.Host}").ToList();
        }

        return (decisions, cdnLines);
    }

    public static async Task<ApplyResult> ApplyAsync(
        IEnumerable<string> groupKeys,
        IProgress<AccelProgress>? progress = null,
        CancellationToken ct = default)
    {
        var (decisions, cdnLines) = await ProbeAsync(groupKeys, progress, ct).ConfigureAwait(false);

        var lines = AccelPlanner.ToHostsLines(decisions, cdnLines);
        if (lines.Count == 0)
            return new ApplyResult(false, 0, 0, "没有任何域名探测到可用地址，保持系统 DNS 不变。");

        var code = await Task.Run(() => HostsService.RunElevated("apply", lines), ct).ConfigureAwait(false);
        if (code != 0)
            return new ApplyResult(false, 0, 0, "写入 Hosts 失败（UAC 被取消或被安全软件拦了）。");

        var hostCount = lines.Sum(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length - 1);

        SaveSnapshot(decisions, lines);

        App.Settings.Data.HostsApplied = true;
        App.Settings.Data.BoostLines = lines;
        App.Settings.Save();

        return new ApplyResult(true, hostCount, lines.Count,
            $"已写入 {hostCount} 个域名（{lines.Count} 条映射）并刷新 DNS。");
    }

    /// <summary>落一份「上次测出来是什么」：界面重开时直接显示，不用再等一轮探测。</summary>
    public static void SaveSnapshot(IEnumerable<AccelDecision> decisions, List<string> lines)
    {
        try
        {
            var list = decisions.ToList();
            var snapshot = new LastSnapshot
            {
                At = DateTime.Now,
                Lines = lines,
                Items = list.Select(d => new LastItem
                {
                    Group = d.Group.Name,
                    Host = d.Host.Host,
                    Ip = d.ChosenIp ?? "",
                    Latency = d.Best?.LatencyText ?? "",
                    Status = d.StatusText
                }).ToList()
            };

            // 原子写：先写临时文件再替换（与 settings.json 同一套做法）
            var json = JsonSerializer.Serialize(snapshot, Json);
            var tmp = LastFile + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllText(tmp, json, System.Text.Encoding.UTF8);
            File.Move(tmp, LastFile, true);
        }
        catch (Exception ex)
        {
            App.LogError(ex, "AccelService.SaveSnapshot");
        }
    }

    public static LastSnapshot? LoadLast()
    {
        try
        {
            if (!File.Exists(LastFile)) return null;
            var text = File.ReadAllText(LastFile);
            return JsonSerializer.Deserialize<LastSnapshot>(text, Json);
        }
        catch { return null; }
    }

    public sealed class LastSnapshot
    {
        public DateTime At { get; set; }
        public List<string> Lines { get; set; } = new();
        public List<LastItem> Items { get; set; } = new();
    }

    public sealed class LastItem
    {
        public string Group { get; set; } = "";
        public string Host { get; set; } = "";
        public string Ip { get; set; } = "";
        public string Latency { get; set; } = "";
        public string Status { get; set; } = "";
    }
}
