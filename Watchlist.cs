using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;


namespace SteamHelper;

/// <summary>收藏（关注价格）条目。</summary>
public sealed class WatchItem
{
    public long AppId { get; set; }
    public string Name { get; set; } = "";
    public int TargetCents { get; set; }          // 低于这个价提醒；0 = 不提醒
    public DateTime Added { get; set; } = DateTime.Now;
    public DateTime? LastNotified { get; set; }
}

/// <summary>本地收藏 + 降价提醒 + 价格曲线 + 总价快照。全部落在 %APPDATA%\SteamHelper\。</summary>
public static class Watchlist
{
    private static string FilePath => Path.Combine(AppPaths.Root, "watchlist.json");
    private static Dictionary<long, WatchItem>? _items;

    private static Dictionary<long, WatchItem> Items
    {
        get
        {
            if (_items != null) return _items;
            try
            {
                if (File.Exists(FilePath))
                    _items = JsonSerializer.Deserialize<Dictionary<long, WatchItem>>(File.ReadAllText(FilePath)) ?? new();
            }
            catch { }
            return _items ??= new Dictionary<long, WatchItem>();
        }
    }

    public static int Count => Items.Count;
    public static bool Has(long appId) => Items.ContainsKey(appId);
    public static WatchItem? Get(long appId) => Items.TryGetValue(appId, out var it) ? it : null;
    public static List<WatchItem> All => Items.Values.OrderByDescending(x => x.Added).ToList();

    public static void Add(long appId, string name, int targetCents = 0)
    {
        var it = Items.TryGetValue(appId, out var old) ? old : new WatchItem { AppId = appId, Added = DateTime.Now };
        it.Name = string.IsNullOrWhiteSpace(name) ? it.Name : name;
        if (targetCents > 0) it.TargetCents = targetCents;
        Items[appId] = it;
        Save();
    }

    public static void SetTarget(long appId, int targetCents)
    {
        if (!Items.TryGetValue(appId, out var it)) return;
        it.TargetCents = targetCents;
        it.LastNotified = null;
        Save();
    }

    public static void Remove(long appId)
    {
        if (Items.Remove(appId)) Save();
    }

    /// <summary>价格到了目标价就提醒一次（同一天不重复唠叨）。</summary>
    public static void CheckAlert(long appId, string name, int cents)
    {
        var it = Get(appId);
        if (it == null || it.TargetCents <= 0 || cents <= 0) return;
        if (cents > it.TargetCents) return;
        if (it.LastNotified.HasValue && it.LastNotified.Value.Date == DateTime.Today) return;

        it.LastNotified = DateTime.Now;
        Save();
        try { Notifications.Add("降价提醒", $"「{name}」现在 ¥{cents / 100.0:F2}，已低于你设的 ¥{it.TargetCents / 100.0:F2}", "deal"); } catch { }
        try { Toast.Show($"降价提醒：「{name}」¥{cents / 100.0:F2}（目标 ¥{it.TargetCents / 100.0:F2}）", "ok", 8000); } catch { }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Items, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}

/// <summary>每个游戏的价格时间序列（一张图要用的数据）。</summary>
public static class PriceSeries
{
    private sealed class Point { public DateTime At { get; set; } public int Cents { get; set; } }

    private static string FilePath => Path.Combine(AppPaths.Root, "price-series.json");
    private static Dictionary<string, List<Point>>? _all;

    private static Dictionary<string, List<Point>> All
    {
        get
        {
            if (_all != null) return _all;
            try
            {
                if (File.Exists(FilePath))
                    _all = JsonSerializer.Deserialize<Dictionary<string, List<Point>>>(File.ReadAllText(FilePath)) ?? new();
            }
            catch { }
            return _all ??= new Dictionary<string, List<Point>>();
        }
    }

    /// <summary>记一次观察到的价格：同一天只留最后一条，值没变就不记，最多留 60 条。</summary>
    public static void Record(long appId, int cents)
    {
        if (cents <= 0) return;
        var key = appId.ToString();
        if (!All.TryGetValue(key, out var list)) All[key] = list = new List<Point>();

        var today = DateTime.Today;
        if (list.Count > 0 && list[^1].At.Date == today)
        {
            if (list[^1].Cents != cents) { list[^1].Cents = cents; list[^1].At = DateTime.Now; Dirty(); }
            return;
        }

        if (list.Count > 0 && list[^1].Cents == cents) return;   // 价格没变不重复记点
        list.Add(new Point { At = DateTime.Now, Cents = cents });
        if (list.Count > 60) list.RemoveAt(0);
        Dirty();
    }

    public static List<(DateTime at, int cents)> Series(long appId)
    {
        if (!All.TryGetValue(appId.ToString(), out var list) || list.Count == 0) return new();
        return list.Select(p => (p.At, p.Cents)).ToList();
    }

    public static int Lowest(long appId)
    {
        var s = Series(appId);
        return s.Count == 0 ? 0 : s.Min(x => x.cents);
    }

    private static bool _pending;

    private static void Dirty()
    {
        // 取价是并发 6 的批量循环，别每记一条就写盘
        if (_pending) return;
        _pending = true;
        _ = Task.Run(async () =>
        {
            await Task.Delay(1500);
            try
            {
                Directory.CreateDirectory(AppPaths.Root);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(All));
            }
            catch { }
            finally { _pending = false; }
        });
    }
}

/// <summary>账号总价的每日快照（统计页画趋势用）。</summary>
public static class ValueHistory
{
    public sealed class Snapshot { public DateTime At { get; set; } public int Cents { get; set; } public int Games { get; set; } }

    private static string FilePath => Path.Combine(AppPaths.Root, "value-history.json");

    public static List<Snapshot> All()
    {
        try
        {
            if (!File.Exists(FilePath)) return new();
            return JsonSerializer.Deserialize<List<Snapshot>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { return new(); }
    }

    public static void Record(int cents, int games)
    {
        try
        {
            var all = All();
            var today = DateTime.Today;
            var last = all.LastOrDefault(x => x.At.Date == today);
            if (last != null) { last.Cents = cents; last.Games = games; last.At = DateTime.Now; }
            else all.Add(new Snapshot { At = DateTime.Now, Cents = cents, Games = games });
            if (all.Count > 120) all.RemoveRange(0, all.Count - 120);

            Directory.CreateDirectory(AppPaths.Root);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}

/// <summary>极简折线图：宽度固定、高度固定，纵轴自动夹到最小值与最大值之间。</summary>
public static class MiniChart
{
    public static FrameworkElement Build(IReadOnlyList<(DateTime at, int cents)> points, double width = 372, double height = 92, Brush? brush = null)
    {
        var canvas = new Canvas { Width = width, Height = height, Background = Brushes.Transparent };

        if (points.Count < 2)
        {
            canvas.Children.Add(new TextBlock
            {
                Text = points.Count == 1 ? $"只记到 1 个价格点（¥{points[0].cents / 100.0:F2}），多刷几次就有曲线" : "还没有价格记录",
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["TextSecondary"],
                Margin = new Thickness(2, height / 2 - 8, 0, 0)
            });
            return canvas;
        }

        var min = points.Min(p => p.cents);
        var max = points.Max(p => p.cents);
        if (max == min) max = min + 100;

        var stepX = width / Math.Max(1, points.Count - 1);
        var line = new System.Windows.Shapes.Polyline
        {
            Stroke = brush ?? (Brush)Application.Current.Resources["AccentBrush"],
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round
        };

        for (var i = 0; i < points.Count; i++)
        {
            var x = i * stepX;
            var y = height - 8 - (points[i].cents - min) * (height - 16) / (double)(max - min);
            line.Points.Add(new Point(x, y));
        }
        canvas.Children.Add(line);

        var hi = new TextBlock { Text = $"¥{max / 100.0:F2}", FontSize = 10, Foreground = (Brush)Application.Current.Resources["TextSecondary"] };
        Canvas.SetLeft(hi, 2); Canvas.SetTop(hi, 0);
        var lo = new TextBlock { Text = $"¥{min / 100.0:F2}", FontSize = 10, Foreground = (Brush)Application.Current.Resources["TextSecondary"] };
        Canvas.SetLeft(lo, 2); Canvas.SetTop(lo, height - 16);
        canvas.Children.Add(hi);
        canvas.Children.Add(lo);

        return canvas;
    }
}

/// <summary>启动后补数据：缺什么抓什么（标签 / 分类 / 成就），一次只跑一轮。</summary>
public static class StartupFetch
{
    private static int _running;

    /// <summary>后台补数据的当前状态（统计页读它显示，不再弹一堆提示）。</summary>
    public static string Status { get; private set; } = "还没开始";

    public static int TagOk { get; private set; }
    public static int AchOk { get; private set; }
    public static bool Running => _running == 1;

    public static async Task RunAsync()
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        try
        {
            if (!App.Settings.Data.AutoFetchOnStart) { Status = "已关闭（设置里打开了自动补数据才跑）"; return; }

            Status = "正在等库加载…";
            // 启动瞬间库可能还没加载完（要读 API / 本地文件）—— 最多等 40 秒
            List<GameEntry> games = new();
            for (var i = 0; i < 40; i++)
            {
                games = LibraryService.LoadAll();
                if (games.Count > 0) break;
                await Task.Delay(1000);
            }
            if (games.Count == 0) { Status = "库是空的，没什么可补"; return; }
            Diagnostics.Dump("库已就绪");   // 先落一份基线：后面哪一步卡住都能对比

            // ⓪ 已购全量：库 / 统计 / 估值的共同数据源。以前这段只写在「库」页里，
            //    所以不先进库页的话，估值永远只看到已安装的 24 个。
            try
            {
                var apiKey = App.Settings.Data.ApiKey;
                if (!string.IsNullOrWhiteSpace(apiKey) && SteamContext.SteamId64 > 0)
                {
                    Status = "正在同步已购游戏…";
                    var url = $"https://api.steampowered.com/IPlayerService/GetOwnedGames/v1/?key={apiKey}" +
                              $"&steamid={SteamContext.SteamId64}&include_appinfo=1&include_played_free_games=1";
                    var json = await Http.ProxyGetAsync(url, App.Settings.Data.Cookie ?? "", TimeSpan.FromSeconds(25));
                    if (!string.IsNullOrWhiteSpace(json) && json.TrimStart().StartsWith("{"))
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(json);
                        if (doc.RootElement.TryGetProperty("response", out var resp) &&
                            resp.TryGetProperty("games", out var arr) && arr.ValueKind == System.Text.Json.JsonValueKind.Array)
                        {
                            var owned = new List<(long, string, int)>();
                            foreach (var g in arr.EnumerateArray())
                            {
                                var id = g.TryGetProperty("appid", out var a) ? a.GetInt64() : 0;
                                if (id <= 0) continue;
                                var nm = g.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                                var mins = g.TryGetProperty("playtime_forever", out var pt) ? pt.GetInt32() : 0;
                                owned.Add((id, nm, mins));
                            }
                            if (owned.Count > 0)
                            {
                                LibraryService.RememberOwned(owned);
                                games = LibraryService.LoadAll();   // 合并后重读，后面抓标签也跟着用全量
                            }
                        }
                    }
                }
            }
            catch { /* 拿不到就继续用本地清单 */ }

            // ① 登录态数据（余额 / 点数 / 好友 / 资料）—— 没有 Cookie 会直接跳过
            Status = "正在同步登录态数据…";
            try { await CookieSync.RunAsync(); } catch { }

            // ② 标签 + 商店分类（抓标签会顺带补 appdetails）
            var needTags = games.Where(g => StoreService.GetCachedTags(g.AppId).Count == 0 && !StoreService.HasTriedTags(g.AppId))
                                .Select(g => g.AppId).Take(600).ToList();
            var total = needTags.Count;
            var done = 0;
            if (total > 0)
            {
                Status = $"正在补标签 0/{total}…";
                using var gate = new SemaphoreSlim(4);
                await Task.WhenAll(needTags.Select(async id =>
                {
                    await gate.WaitAsync();
                    try { await StoreService.GetTagsAsync(id); } catch { }
                    finally
                    {
            try { Diagnostics.Dump("启动补数据结束"); } catch { }
                        gate.Release();
                        var now = Interlocked.Increment(ref done);
                        if (now % 10 == 0) Status = $"正在补标签 {now}/{total}…";
                    }
                }));
            }
            TagOk = total;

            // ③ 成就（只补没抓过的）
            var needAch = games.Where(g => AchievementStore.Get(g.AppId) == null).Select(g => g.AppId).Take(600).ToList();
            AchOk = needAch.Count;
            if (needAch.Count > 0)
            {
                Status = $"正在补成就 0/{needAch.Count}…";
                await AchievementStore.PrefetchAsync(needAch, (d, all) =>
                {
                    if (d % 10 == 0 || d == all) Status = $"正在补成就 {d}/{all}…";
                });
            }

            // （收尾诊断挪到 finally）

            Status = total + needAch.Count == 0
                ? $"数据已经齐了（{games.Count} 个游戏）"
                : $"后台补完：标签 {total} 个、成就 {needAch.Count} 个（共 {games.Count} 个游戏）";
        }
        catch (Exception ex)
        {
            App.LogError(ex, "StartupFetch");
            Status = "补数据出错：" + ex.Message;
        }
        finally
        {
            _running = 0;
        }
    }
}
