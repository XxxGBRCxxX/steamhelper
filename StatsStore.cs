using System.IO;
using System.Text.Json;

namespace SteamHelper;

public class DailyStat
{
    public Dictionary<string, int> Apps { get; set; } = new();   // appid -> 当天为止的累计分钟
}

public class Sample
{
    public long T { get; set; }              // unix 秒
    public string Day { get; set; } = "";    // yyyy-MM-dd
    public long AppId { get; set; }
    public int Minutes { get; set; }         // 累计分钟
}

public class AccountPoint
{
    public string Day { get; set; } = "";
    public double? Balance { get; set; }
    public int? Points { get; set; }
    public int? Friends { get; set; }
}

public class StatsData
{
    public Dictionary<string, DailyStat> Days { get; set; } = new();
    public List<Sample> Samples { get; set; } = new();
    public List<AccountPoint> Account { get; set; } = new();

    /// <summary>第一次见到某个游戏时的累计分钟：没有前一天数据时用它当基线，避免把历史总量算进今天。</summary>
    public Dictionary<string, int> Baseline { get; set; } = new();
}

/// <summary>
/// 本地时长统计：Steam 只给「累计分钟」，所以每天存一次快照，逐日做差得到当天增量。
/// 采样在启动时与运行期间每 10 分钟做一次。
/// </summary>
public static class StatsStore
{
    private static readonly string FilePath = Path.Combine(AppPaths.Root, "stats.json");
    private static StatsData _data = new();
    private static bool _loaded;
    private static readonly object Gate = new();

    public static StatsData Data
    {
        get
        {
            if (!_loaded) Load();
            return _data;
        }
    }

    private static void Load()
    {
        lock (Gate)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                AppPaths.Ensure();
                if (File.Exists(FilePath))
                    _data = JsonSerializer.Deserialize<StatsData>(File.ReadAllText(FilePath)) ?? new StatsData();
            }
            catch
            {
                _data = new StatsData();
            }
        }
    }

    private static void Save()
    {
        try
        {
            AppPaths.Ensure();
            File.WriteAllText(FilePath, JsonSerializer.Serialize(_data));
        }
        catch
        {
            // 统计写不进去不影响其它功能
        }
    }

    /// <summary>记录一次快照。source 为 localconfig 里的累计分钟。</summary>
    public static void Sample(IReadOnlyDictionary<long, int> minutes)
    {
        lock (Gate)
        {
            Load();
            var now = DateTime.Now;
            var day = now.ToString("yyyy-MM-dd");

            if (!_data.Days.TryGetValue(day, out var daily))
            {
                daily = new DailyStat();
                _data.Days[day] = daily;
            }

            foreach (var (appId, m) in minutes)
            {
                if (m <= 0) continue;
                var key = appId.ToString();
                daily.Apps[key] = m;
                if (!_data.Baseline.ContainsKey(key)) _data.Baseline[key] = m;
                _data.Samples.Add(new Sample
                {
                    T = new DateTimeOffset(now).ToUnixTimeSeconds(),
                    Day = day,
                    AppId = appId,
                    Minutes = m
                });
            }

            // 只留最近 60 天的明细采样，避免文件无限长
            var cutoff = new DateTimeOffset(now.AddDays(-60)).ToUnixTimeSeconds();
            _data.Samples.RemoveAll(s => s.T < cutoff);

            // 条数上限：一天刷几次统计页 × 几百个游戏，60 天能攒到几十万条，
            // 每次渲染还要全量排序。超过 2 万条就丢最旧的。
            const int maxSamples = 20000;
            if (_data.Samples.Count > maxSamples)
                _data.Samples.RemoveRange(0, _data.Samples.Count - maxSamples);

            var keepDays = _data.Days.Keys.OrderByDescending(k => k).Take(400).ToHashSet();
            foreach (var k in _data.Days.Keys.Where(k => !keepDays.Contains(k)).ToList())
                _data.Days.Remove(k);

            Save();
        }
    }

    public static void SampleAccount(double? balance, int? points, int? friends)
    {
        lock (Gate)
        {
            Load();
            var day = DateTime.Now.ToString("yyyy-MM-dd");
            var point = _data.Account.FirstOrDefault(a => a.Day == day);
            if (point == null)
            {
                point = new AccountPoint { Day = day };
                _data.Account.Add(point);
            }

            if (balance.HasValue) point.Balance = balance;
            if (points.HasValue) point.Points = points;
            if (friends.HasValue) point.Friends = friends;

            _data.Account = _data.Account.OrderBy(a => a.Day).TakeLast(730).ToList();
            Save();
        }
    }

    public static IReadOnlyList<AccountPoint> AccountHistory
    {
        get { Load(); return _data.Account.OrderBy(a => a.Day).ToList(); }
    }

    /// <summary>某天各游戏的增量（相比上一次有数据的日期）。</summary>
    public static Dictionary<long, int> DeltaForDay(string day)
    {
        var result = new Dictionary<long, int>();
        var data = Data;
        if (!data.Days.TryGetValue(day, out var today)) return result;

        var prevKey = data.Days.Keys.Where(k => string.CompareOrdinal(k, day) < 0).OrderByDescending(k => k).FirstOrDefault();
        var prev = prevKey != null && data.Days.TryGetValue(prevKey, out var p) ? p : new DailyStat();

        foreach (var (appIdText, cum) in today.Apps)
        {
            if (!long.TryParse(appIdText, out var appId)) continue;
            var before = prev.Apps.TryGetValue(appIdText, out var b)
                ? b
                : (_data.Baseline.TryGetValue(appIdText, out var baseline) ? baseline : cum);
            var delta = cum - before;
            if (delta > 0) result[appId] = delta;
        }
        return result;
    }

    public static List<string> DaysBetween(DateTime from, DateTime to)
    {
        var list = new List<string>();
        for (var d = from.Date; d <= to.Date; d = d.AddDays(1)) list.Add(d.ToString("yyyy-MM-dd"));
        return list;
    }

    /// <summary>区间内每个游戏的增量。</summary>
    public static Dictionary<long, int> DeltaForRange(DateTime from, DateTime to)
    {
        var sum = new Dictionary<long, int>();
        foreach (var day in DaysBetween(from, to))
        {
            foreach (var (appId, m) in DeltaForDay(day))
                sum[appId] = sum.TryGetValue(appId, out var s) ? s + m : m;
        }
        return sum;
    }

    /// <summary>当天按小时聚合（来自 samples），用于「今日」折线。</summary>
    public static Dictionary<int, int> TodayHourly()
    {
        var data = Data;
        var day = DateTime.Now.ToString("yyyy-MM-dd");
        var todaySamples = data.Samples.Where(s => s.Day == day).OrderBy(s => s.T).ToList();
        var result = new Dictionary<int, int>();
        if (todaySamples.Count == 0) return result;

        // 每个 app 的首个采样当作当天起点
        var baseline = new Dictionary<long, int>();
        foreach (var s in todaySamples)
            if (!baseline.ContainsKey(s.AppId)) baseline[s.AppId] = s.Minutes;

        var running = 0;
        var lastKnown = new Dictionary<long, int>(baseline);
        foreach (var s in todaySamples)
        {
            var before = lastKnown.TryGetValue(s.AppId, out var v) ? v : 0;
            var delta = s.Minutes - before;
            if (delta > 0) running += delta;
            lastKnown[s.AppId] = s.Minutes;

            var hour = DateTimeOffset.FromUnixTimeSeconds(s.T).ToLocalTime().Hour;
            result[hour] = running;
        }
        return result;
    }
}
