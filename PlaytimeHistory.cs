using System.IO;
using System.Text.Json;

namespace SteamHelper;

/// <summary>
/// 每天记一次「每个游戏累计游玩分钟」，用来算「本周新增时长 / 最近 7 天在玩什么」。
/// 只留最近 45 天，文件很小（每游戏一行）。
/// </summary>
public static class PlaytimeHistory
{
    public sealed class Day
    {
        public string Date { get; set; } = "";
        public Dictionary<string, int> Minutes { get; set; } = new();
    }

    private static string FilePath => Path.Combine(AppPaths.Root, "playtime-history.json");
    private static List<Day>? _cache;

    private static List<Day> All
    {
        get
        {
            if (_cache != null) return _cache;
            try
            {
                _cache = File.Exists(FilePath)
                    ? JsonSerializer.Deserialize<List<Day>>(File.ReadAllText(FilePath)) ?? new()
                    : new();
            }
            catch { _cache = new(); }
            return _cache;
        }
    }

    /// <summary>记/更新今天的快照（启动后调一次即可）。</summary>
    public static void RecordToday(IEnumerable<GameEntry> games)
    {
        try
        {
            var today = DateTime.Now.ToString("yyyy-MM-dd");
            var map = new Dictionary<string, int>();
            foreach (var g in games)
                if (g.PlaytimeMinutes > 0) map[g.AppId.ToString()] = g.PlaytimeMinutes;

            if (map.Count == 0) return;

            var list = All;
            var day = list.FirstOrDefault(d => d.Date == today);
            if (day == null) list.Add(new Day { Date = today, Minutes = map });
            else day.Minutes = map;

            if (list.Count > 45)
            {
                list.Sort((a, b) => string.CompareOrdinal(a.Date, b.Date));
                list.RemoveRange(0, list.Count - 45);
            }

            var snapshot = list.ToList();
            _ = Task.Run(() =>
            {
                try { File.WriteAllText(FilePath, JsonSerializer.Serialize(snapshot)); } catch { }
            });
        }
        catch (Exception ex) { App.LogError(ex, "PlaytimeHistory.RecordToday"); }
    }

    /// <summary>最近 days 个自然日里每个游戏新增了多少分钟（用窗口最早一天减最后一天）。</summary>
    public static List<(long appId, int addedMinutes)> RecentGains(int days = 7)
    {
        try
        {
            var list = All.OrderBy(d => d.Date).ToList();
            if (list.Count < 2) return new List<(long, int)>();

            // 按「最近 N 个自然日」过滤，而不是「最后 N 条有记录的日子」：
            // 中间断档几天时，过去会把两周前的数据当成「本周」，数字看起来忽大忽小。
            var cutoff = DateTime.Now.Date.AddDays(-(days - 1)).ToString("yyyy-MM-dd");
            var window = list.Where(d => string.CompareOrdinal(d.Date, cutoff) >= 0).ToList();
            if (window.Count < 2) return new List<(long, int)>();

            var first = window[0].Minutes;
            var last = window[^1].Minutes;

            var gains = new List<(long, int)>();
            foreach (var (key, minutes) in last)
            {
                var prev = first.TryGetValue(key, out var p) ? p : 0;
                var delta = minutes - prev;
                if (delta > 0 && long.TryParse(key, out var id)) gains.Add((id, delta));
            }
            return gains.OrderByDescending(x => x.Item2).ToList();
        }
        catch { return new List<(long, int)>(); }
    }

    public static int DaysRecorded()
    {
        try { return All.Count; } catch { return 0; }
    }
}
