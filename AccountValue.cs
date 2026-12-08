using System.IO;
using System.Text.Json;

namespace SteamHelper;

/// <summary>账号估值：把库里的游戏按当前商店价格累加。价格缓存在 value.json（默认 3 天）。</summary>
public static class AccountValue
{
    private static string CachePath => Path.Combine(AppPaths.Root, "value.json");
    private static Dictionary<string, (int cents, DateTime at)>? _cache;

    private static Dictionary<string, (int cents, DateTime at)> Cache
    {
        get
        {
            if (_cache != null) return _cache;
            try
            {
                if (File.Exists(CachePath))
                {
                    var raw = JsonSerializer.Deserialize<Dictionary<string, long[]>>(File.ReadAllText(CachePath));
                    _cache = new();
                    if (raw != null)
                        foreach (var kv in raw)
                            if (kv.Value.Length >= 2)
                                _cache[kv.Key] = ((int)kv.Value[0], DateTimeOffset.FromUnixTimeSeconds(kv.Value[1]).LocalDateTime);
                }
                else _cache = new();
            }
            catch { _cache = new(); }
            return _cache;
        }
    }

    public static void Save()
    {
        try
        {
            AppPaths.Ensure();
            var flat = Cache.ToDictionary(kv => kv.Key,
                kv => new[] { (long)kv.Value.cents, (long)new DateTimeOffset(kv.Value.at).ToUnixTimeSeconds() });
            File.WriteAllText(CachePath, JsonSerializer.Serialize(flat));
        }
        catch { }
    }

    /// <summary>这次估算到目前为止的累计金额（元）：界面在进度回调里读它，做到「边取价边加」。</summary>
    public static double RunningTotal { get; private set; }

    /// <summary>逐个取价并累加；progress(已完成, 总数)。返回（总价 元, 成功数, 失败数）。</summary>
    public static async Task<(double total, int ok, int fail)> EstimateAsync(
        IReadOnlyList<long> appIds, Action<int, int>? progress, CancellationToken ct = default)
    {
        var cache = Cache;
        var gate = new SemaphoreSlim(8);
        var done = 0;
        var ok = 0;
        var fail = 0;
        double total = 0;
        RunningTotal = 0;   // 每次重新估算都从 0 起
        var locker = new object();

        var tasks = appIds.Distinct().Select(async id =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var key = id.ToString();
                int cents;

                if (cache.TryGetValue(key, out var hit) && (DateTime.Now - hit.at).TotalDays < 3)
                {
                    cents = hit.cents;
                }
                else
                {
                    var d = await StoreService.GetAsync(id);
                    cents = 0;
                    if (d.Loaded && d.Price != "免费")
                    {
                        // 统一走 PriceHistory.ParseCents：它按十进制解析（"¥ 35" → 3500 分）。
                        // 过去这里把价格里的数字直接当「分」，无小数的价格会少 100 倍，
                        // 与价格史低页的口径也对不上（同一游戏两个页面两个价）。
                        cents = PriceHistory.ParseCents(d.Price);
                    }
                    if (cents > 0) cache[key] = (cents, DateTime.Now);
                }

                lock (locker)
                {
                    if (cents > 0) { total += cents / 100.0; ok++; RunningTotal = total; }
                    else fail++;
                }
            }
            catch
            {
                lock (locker) fail++;
            }
            finally
            {
                gate.Release();
                lock (locker)
                {
                    done++;
                    if (done % 10 == 0 || done == appIds.Count) progress?.Invoke(done, appIds.Count);
                }
            }
        });

        await Task.WhenAll(tasks);
        Save();
        return (total, ok, fail);
    }
}
