using System.IO;
using System.Text.Json;

namespace SteamHelper;

/// <summary>成就缓存：appid → 已解锁 / 总数 / 记录时间。用于「完美通关」判断，避免每次重拉。</summary>
public static class AchievementStore
{
    public sealed class Entry
    {
        public int Unlocked { get; set; }
        public int Total { get; set; }
        public DateTime At { get; set; }
    }

    private static string FilePath => Path.Combine(AppPaths.Root, "achievements.json");

    // 并发字典：抓成就是 4 路并发（PrefetchAsync），过去写普通 Dictionary 会偶发
    // "Operations that change non-concurrent collections…" 甚至整份 achievements.json 只写一半。
    private static System.Collections.Concurrent.ConcurrentDictionary<string, Entry>? _cache;

    private static System.Collections.Concurrent.ConcurrentDictionary<string, Entry> All
    {
        get
        {
            if (_cache != null) return _cache;
            var map = new System.Collections.Concurrent.ConcurrentDictionary<string, Entry>();
            try
            {
                if (File.Exists(FilePath))
                {
                    var json = File.ReadAllText(FilePath);
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, Entry>>(json,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (loaded != null)
                        foreach (var kv in loaded) map[kv.Key] = kv.Value;
                }
            }
            catch
            {
                // 文件坏了就从空表开始，不影响使用
            }
            _cache = map;
            return map;
        }
    }

    public static (int unlocked, int total)? Get(long appId)
    {
        var key = appId.ToString();
        return All.TryGetValue(key, out var e) && e.Total > 0 ? (e.Unlocked, e.Total) : null;
    }

    /// <summary>这个游戏的成就是否在 hours 小时内抓过（抓成就时就跳过，做增量刷新）。</summary>
    public static bool IsFresh(long appId, double hours = 24)
    {
        var key = appId.ToString();
        return All.TryGetValue(key, out var e) && e.Total > 0 &&
               (DateTime.Now - e.At).TotalHours < hours;
    }

    public static bool IsPerfect(long appId)
    {
        var v = Get(appId);
        return v.HasValue && v.Value.total > 0 && v.Value.unlocked >= v.Value.total;
    }

    public static void Set(long appId, int unlocked, int total)
    {
        if (total <= 0) return;
        All[appId.ToString()] = new Entry { Unlocked = unlocked, Total = total, At = DateTime.Now };
    }

    public static void Save()
    {
        try
        {
            AppPaths.Ensure();

            // 先拍快照再序列化：抓成就的线程可能正在写，直接序列化活字典会抛「集合被修改」
            var snapshot = All.ToDictionary(kv => kv.Key, kv => kv.Value);
            var json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = false });

            // 原子写：先写临时文件再替换，避免写到一半进程退出留下半份 json
            var tmp = FilePath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllText(tmp, json);
            File.Move(tmp, FilePath, true);
        }
        catch
        {
            // 缓存写失败不影响功能
        }
    }

    public static int Count => All.Count;

    /// <summary>批量抓取成就（需要 Web API Key）。</summary>
    public static async Task<int> PrefetchAsync(IReadOnlyList<long> appIds, Action<int, int>? progress, int concurrency = 4)
    {
        var key = App.Settings.Data.ApiKey;
        var sid = SteamContext.SteamId64;
        if (string.IsNullOrWhiteSpace(key) || sid <= 0) return 0;

        var done = 0;
        var ok = 0;
        using var gate = new SemaphoreSlim(concurrency);

        var tasks = appIds.Select(async appId =>
        {
            await gate.WaitAsync();
            try
            {
                var url = $"https://api.steampowered.com/ISteamUserStats/GetPlayerAchievements/v1/?key={key}&steamid={sid}&appid={appId}&l=schinese";
                // 和网页/愿望单一样走 127.0.0.1:443 反代，否则直连 api.steampowered.com 会返回 null
                var text = await Http.ProxyGetAsync(url, App.Settings.Data.Cookie ?? "", TimeSpan.FromSeconds(15));
                if (string.IsNullOrWhiteSpace(text) || !text.Contains("\"achievements\"")) return;

                using var doc = JsonDocument.Parse(text);
                if (!doc.RootElement.TryGetProperty("playerstats", out var ps) ||
                    !ps.TryGetProperty("achievements", out var arr) || arr.ValueKind != JsonValueKind.Array) return;

                var total = 0;
                var unlocked = 0;
                foreach (var a in arr.EnumerateArray())
                {
                    total++;
                    if (a.TryGetProperty("achieved", out var ac) && ac.GetInt32() == 1) unlocked++;
                }

                if (total > 0)
                {
                    Set(appId, unlocked, total);
                    ok++;
                }
            }
            catch
            {
                // 单个失败不影响其它
            }
            finally
            {
                gate.Release();
                var n = Interlocked.Increment(ref done);
                progress?.Invoke(n, appIds.Count);
            }
        });

        await Task.WhenAll(tasks);
        Save();
        return ok;
    }
}
