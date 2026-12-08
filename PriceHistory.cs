using System.IO;
using System.Text.Json;

namespace SteamHelper;

/// <summary>
/// 愿望单价格历史：每天记一次最终价，能看「史低」并做降价提醒。
/// 数据在 price-history.json，每个 appid 最多留 120 条。
/// </summary>
public static class PriceHistory
{
    public sealed class Point
    {
        public string Date { get; set; } = "";
        public int Cents { get; set; }
        public int Percent { get; set; }
    }

    private static string FilePath => Path.Combine(AppPaths.Root, "price-history.json");
    private static Dictionary<string, List<Point>>? _cache;

    private static Dictionary<string, List<Point>> All
    {
        get
        {
            if (_cache != null) return _cache;
            try
            {
                _cache = File.Exists(FilePath)
                    ? JsonSerializer.Deserialize<Dictionary<string, List<Point>>>(File.ReadAllText(FilePath)) ?? new()
                    : new();
            }
            catch { _cache = new(); }
            return _cache;
        }
    }

    /// <summary>记一次价格（同一天只保留一条，后来的覆盖）。</summary>
    public static void Record(long appId, int cents, int percent)
    {
        try
        {
            if (cents <= 0) return;

            var key = appId.ToString();
            if (!All.TryGetValue(key, out var list)) All[key] = list = new List<Point>();

            var today = DateTime.Now.ToString("yyyy-MM-dd");
            var exist = list.FirstOrDefault(p => p.Date == today);
            if (exist != null)
            {
                if (exist.Cents == cents && exist.Percent == percent) return;   // 没变化就不写盘
                exist.Cents = cents;
                exist.Percent = percent;
            }
            else
            {
                list.Add(new Point { Date = today, Cents = cents, Percent = percent });
                if (list.Count > 120) list.RemoveRange(0, list.Count - 120);
            }

            Save();
        }
        catch (Exception ex) { App.LogError(ex, "PriceHistory.Record"); }
    }

    private static void Save()
    {
        try
        {
            var snapshot = All.ToDictionary(kv => kv.Key, kv => kv.Value);
            _ = Task.Run(() =>
            {
                try { File.WriteAllText(FilePath, JsonSerializer.Serialize(snapshot)); } catch { }
            });
        }
        catch { }
    }

    public static int LowestCents(long appId)
        => All.TryGetValue(appId.ToString(), out var l) && l.Count > 0 ? l.Min(p => p.Cents) : 0;

    /// <summary>
    /// 不含今天的历史最低价。判断「正在史低」必须用它：
    /// 过去拿「含今天的全量最低」跟「今天价」比，只要有任意一条记录就恒成立，
    /// 周报会把收藏里的每个游戏都说成「史低」。
    /// </summary>
    public static int LowestCentsBeforeToday(long appId)
    {
        if (!All.TryGetValue(appId.ToString(), out var l) || l.Count == 0) return 0;
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        var past = l.Where(p => !string.Equals(p.Date, today, StringComparison.Ordinal)).ToList();
        return past.Count > 0 ? past.Min(p => p.Cents) : 0;
    }

    public static int LastCents(long appId)
        => All.TryGetValue(appId.ToString(), out var l) && l.Count > 0 ? l[^1].Cents : 0;

    public static int Days(long appId)
        => All.TryGetValue(appId.ToString(), out var l) ? l.Count : 0;

    /// <summary>从「¥ 37.80」这种字符串里抠出分。</summary>
    public static int ParseCents(string? price)
    {
        if (string.IsNullOrWhiteSpace(price)) return 0;

        // 只取第一个「数字/千分位/小数」段：过去把整串里的数字全拼起来，
        // 「-50% ¥ 35」会被解析成 5035 分（把折扣百分比也当成了价格）。
        var m = System.Text.RegularExpressions.Regex.Match(price, @"\d[\d,]*(\.\d+)?");
        if (!m.Success) return 0;

        var text = m.Value.Replace(",", "");
        return decimal.TryParse(text, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var v)
            ? (int)Math.Round(v * 100)
            : 0;
    }

    /// <summary>
    /// 刷新愿望单里每个游戏的价格并记录；返回（记录数，新低数，降价提醒文案）。
    /// 只在用户点按钮时跑，避免后台被 Steam 限流。
    /// </summary>
    public static async Task<(int recorded, int newLows, List<string> alerts)> RefreshWishlistAsync()
    {
        var recorded = 0;
        var lows = 0;
        var alerts = new List<string>();
        var threshold = Math.Max(10, App.Settings.Data.PriceAlertPercent);

        foreach (var w in Watchlist.All.ToList())
        {
            try
            {
                var d = await StoreService.GetAsync(w.AppId);
                if (d == null || string.IsNullOrWhiteSpace(d.Price)) continue;

                var cents = ParseCents(d.Price);
                if (cents <= 0) continue;

                var beforeLow = LowestCents(w.AppId);
                Record(w.AppId, cents, d.DiscountPercent);   // 折扣列过去写死 0，图表/统计全无效
                recorded++;

                if (beforeLow > 0 && cents < beforeLow)
                {
                    lows++;
                    var drop = 100.0 * (beforeLow - cents) / beforeLow;
                    if (drop >= threshold)
                        alerts.Add($"{w.Name}：¥{(beforeLow / 100.0):F2} → ¥{(cents / 100.0):F2}（降 {drop:F0}%）");
                }
            }
            catch { }
        }

        foreach (var a in alerts.Take(5))
            Notifications.Add("愿望单降价", a, "ok");

        return (recorded, lows, alerts);
    }
}
