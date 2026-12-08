using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SteamHelper;

public partial class StatsPage : UserControl, IRefreshable
{
    private List<GameEntry> _games = new();
    private Dictionary<long, int> _totalMinutes = new();
    private (long appId, int unlocked, int total)[] _ach = Array.Empty<(long, int, int)>();
    private bool _busy;

    public StatsPage()
    {
        InitializeComponent();
        RankSort.SelectedIndex = 0;
        ChartHost.SizeChanged += (_, _) => BuildTimeView();
        Loaded += (_, _) => Refresh();
    }

    public void Refresh()
    {
        _games = LibraryService.LoadAll();
        _totalMinutes = LibraryService.LoadPlaytimeMapPublic()
            .ToDictionary(kv => kv.Key, kv => kv.Value.minutes);

        // 每次刷新都记一次快照，保证「今日」有数据
        StatsStore.Sample(_totalMinutes.ToDictionary(kv => kv.Key, kv => kv.Value));

        // 每天记一次每游戏累计时长：周报的「本周新增 / Top5」全靠它。
        // 过去这个函数零调用方，playtime-history.json 永远不存在，周报固定显示「还差几天数据」。
        PlaytimeHistory.RecordToday(_games);

        BuildTimeView();
        BuildRank();
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        TimeView.Visibility = TabTime.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        AchView.Visibility = TabAch.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        RankView.Visibility = TabRank.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        AccountView.Visibility = TabAccount.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (TabAccount.IsChecked == true) BuildAccount();
    }

    // ───────── 账户趋势 ─────────
    private async void SampleAccount_Click(object sender, RoutedEventArgs e) => await SampleAccountAsync();

    private async void LoginCookie_Click(object sender, RoutedEventArgs e)
    {
        if (!CookieLogin.ShowAndSave(Window.GetWindow(this))) return;
        await SampleAccountAsync();
    }

    private async Task SampleAccountAsync()
    {
        AccountStatsHint.Text = "正在读余额与点数…";

        // 余额 / 点数：能读到就一起写进趋势（以前这里恒传 null，所以趋势图一直是空的）
        var balText = await Session.GetBalanceAsync();
        var ptsText = await Session.GetPointsAsync();

        double? balance = null;
        if (!string.IsNullOrWhiteSpace(balText))
        {
            var digits = balText.Replace("¥", "").Replace("￥", "").Replace(",", "").Trim();
            if (double.TryParse(digits, out var b)) balance = Math.Round(b, 2);
        }

        int? points = null;
        if (!string.IsNullOrWhiteSpace(ptsText) && int.TryParse(ptsText.Replace(",", ""), out var p)) points = p;

        AccountStatsHint.Text = "正在记录好友数…";
        int? friends = Session.HasCookie ? await Session.GetFriendCountAsync() : null;

        StatsStore.SampleAccount(balance, points, friends);
        AccountStatsHint.Text = $"已记录：余额 {(balance?.ToString("F2") ?? "—")} · 点数 {(points?.ToString() ?? "—")} · 好友 {(friends?.ToString() ?? "—")}";
        BuildAccount();
    }

    private void Weekly_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var games = LibraryService.LoadAll();
            var path = WeeklyReport.Generate(games, App.Settings.Data.HiddenApps);
            if (path == null)
            {
                Toast.Show("生成失败，详见 crash.log", "error", 6000);
                return;
            }

            Toast.Show("周报已生成，正在打开…", "ok", 5000);
            try { Shell.Open(path); } catch { }
        }
        catch (Exception ex)
        {
            App.LogError(ex, "StatsPage.Weekly");
            Toast.Show("生成失败：" + ex.Message, "error", 6000);
        }
    }

    private void BuildAccount()
    {
        var history = StatsStore.AccountHistory;
        DrawSeries(BalanceCanvas, history.Where(h => h.Balance.HasValue).Select(h => (h.Day, h.Balance!.Value)).ToList(), "余额");
        DrawSeries(PointsCanvas, history.Where(h => h.Points.HasValue).Select(h => (h.Day, (double)h.Points!.Value)).ToList(), "点数");
        DrawSeries(FriendsCanvas, history.Where(h => h.Friends.HasValue).Select(h => (h.Day, (double)h.Friends!.Value)).ToList(), "好友");

        var last = history.LastOrDefault();
        AccountStatsHint.Text = last == null
            ? "还没有记录。点「立即记录一次」开始积累。"
            : $"共 {history.Count} 天记录；最近 {last.Day}：余额 {(last.Balance?.ToString("F2") ?? "—")} · 点数 {(last.Points?.ToString() ?? "—")} · 好友 {(last.Friends?.ToString() ?? "—")}";
    }

    private void DrawSeries(Canvas canvas, List<(string day, double value)> points, string label)
    {
        canvas.Children.Clear();
        var w = canvas.ActualWidth;
        if (w < 80) w = 900;
        const double h = 110;

        var textBrush = (Brush)Application.Current.Resources["TextSecondary"];
        var accent = (Brush)Application.Current.Resources["AccentBrush"];

        if (points.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = $"{label}：暂无数据",
                FontSize = 11,
                Foreground = textBrush,
                Margin = new Thickness(6, 40, 0, 0)
            };
            canvas.Children.Add(empty);
            return;
        }

        var max = Math.Max(points.Max(p => p.value), 1);
        var min = Math.Min(points.Min(p => p.value), 0);
        var span = Math.Max(1, max - min);

        var poly = new Polyline { Stroke = accent, StrokeThickness = 2 };
        for (int i = 0; i < points.Count; i++)
        {
            var x = points.Count == 1 ? w / 2 : 10 + (w - 20) * i / (points.Count - 1.0);
            var y = h - 12 - (h - 24) * ((points[i].value - min) / span);
            poly.Points.Add(new Point(x, y));
        }
        canvas.Children.Add(poly);

        var first = new TextBlock { Text = points[0].day, FontSize = 9.5, Foreground = textBrush };
        Canvas.SetLeft(first, 6);
        Canvas.SetTop(first, h - 12);
        canvas.Children.Add(first);

        var lastLabel = new TextBlock { Text = $"{points[^1].day} · {points[^1].value:F0}", FontSize = 9.5, Foreground = textBrush };
        Canvas.SetLeft(lastLabel, Math.Max(10, w - 110));
        Canvas.SetTop(lastLabel, h - 12);
        canvas.Children.Add(lastLabel);

        var maxLabel = new TextBlock { Text = max.ToString("F0"), FontSize = 9.5, Foreground = textBrush };
        Canvas.SetLeft(maxLabel, 6);
        Canvas.SetTop(maxLabel, 2);
        canvas.Children.Add(maxLabel);
    }

    private void ExportChart_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            AccountPanel.UpdateLayout();
            var w = (int)Math.Max(AccountPanel.ActualWidth, 600);
            var h = (int)Math.Max(AccountPanel.ActualHeight, 300);

            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle((Brush)Application.Current.Resources["AppBg"], null, new Rect(0, 0, w, h));
                dc.DrawRectangle(new VisualBrush(AccountPanel), null, new Rect(0, 0, w, h));
            }
            bmp.Render(visual);
            bmp.Freeze();

            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "PNG|*.png",
                FileName = $"steam-account-{DateTime.Now:yyyyMMdd-HHmm}.png"
            };
            if (dlg.ShowDialog() != true) return;

            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using var fs = System.IO.File.Create(dlg.FileName);
            enc.Save(fs);
            Toast.Show("已导出：" + dlg.FileName, "ok", 5000);
        }
        catch (Exception ex)
        {
            Toast.Show("导出失败：" + ex.Message, "error");
        }
    }

    private void Range_Changed(object sender, RoutedEventArgs e) => BuildTimeView();

    private void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

    private (DateTime from, DateTime to, bool hourly) CurrentRange()
    {
        var now = DateTime.Now;
        if (RangeToday.IsChecked == true) return (now.Date, now.Date, true);
        if (RangeWeek.IsChecked == true) return (now.Date.AddDays(-6), now.Date, false);
        if (RangeMonth.IsChecked == true) return (new DateTime(now.Year, now.Month, 1), now.Date, false);
        return (new DateTime(now.Year, 1, 1), now.Date, false);
    }

    private void BuildTimeView()
    {
        if (!IsLoaded) return;

        try
        {
            BuildTimeViewCore();
        }
        catch (Exception ex)
        {
            // 统计页任何解析异常都不该把整个应用打断
            ChartCanvas.Children.Clear();
            ChartEmpty.Visibility = Visibility.Visible;
            Toast.Show("统计渲染失败：" + ex.Message, "error");
        }
    }

    private void BuildTimeViewCore()
    {
        var (from, to, hourly) = CurrentRange();
        var delta = StatsStore.DeltaForRange(from, to);
        var total = delta.Values.Sum();

        TotalTime.Text = total >= 60 ? $"{total / 60.0:F1} 小时" : $"{total} 分钟";
        ActiveGames.Text = $"{delta.Count} 个";
        var days = Math.Max(1, (to - from).Days + 1);
        DailyAvg.Text = total > 0 ? $"{total / (double)days:F0} 分钟" : "—";

        var top = delta.OrderByDescending(kv => kv.Value).FirstOrDefault();
        TopGame.Text = top.Key > 0 && top.Value > 0
            ? NameOf(top.Key) + $"（{top.Value} 分钟）"
            : "—";

        // 曲线数据
        var points = new List<(double x, double y)>();
        var labels = new List<string>();

        if (hourly)
        {
            var hours = StatsStore.TodayHourly();
            var maxHour = Math.Max(DateTime.Now.Hour, hours.Count == 0 ? 23 : hours.Keys.Max());

            for (int h = 0; h <= Math.Max(1, maxHour); h++)
            {
                if (hours.TryGetValue(h, out var exact))
                {
                    points.Add((h, exact));
                }
                else
                {
                    // 用「不大于 h 的最近一个采样」补齐，不能对空序列调 Last(predicate)
                    var prev = hours.Where(kv => kv.Key <= h).OrderBy(kv => kv.Key).Select(kv => kv.Value).LastOrDefault();
                    points.Add((h, prev));
                }
                labels.Add($"{h}时");
            }
        }
        else
        {
            var cur = from;
            while (cur <= to)
            {
                var dayKey = cur.ToString("yyyy-MM-dd");
                var dayTotal = StatsStore.DeltaForDay(dayKey).Values.Sum();
                points.Add(((cur - from).TotalDays, dayTotal));
                labels.Add(cur.ToString("MM-dd"));
                cur = cur.AddDays(1);
            }
        }

        if (points.Count == 0 || points.All(p => p.y <= 0))
        {
            ChartEmpty.Visibility = Visibility.Visible;
            ChartCanvas.Children.Clear();
            ChartCanvas.Width = 0;
            ChartCanvas.Height = 0;
            return;
        }

        ChartEmpty.Visibility = Visibility.Collapsed;
        DrawChart(points, labels);
    }

    private void DrawChart(List<(double x, double y)> points, List<string> labels)
    {
        ChartCanvas.Children.Clear();

        var w = ChartHost.ActualWidth - 40;
        var h = ChartHost.ActualHeight - 50;
        if (w < 120 || h < 80) return;

        ChartCanvas.Width = w;
        ChartCanvas.Height = h;
        ChartCanvas.Margin = new Thickness(20, 16, 20, 34);

        var maxY = Math.Max(10, points.Max(p => p.y));
        var maxX = Math.Max(1, points.Max(p => p.x));

        var lineBrush = (Brush)Application.Current.Resources["AccentBrush"];
        var gridBrush = (Brush)Application.Current.Resources["BorderSoft"];
        var textBrush = (Brush)Application.Current.Resources["TextSecondary"];

        // 横向网格 + 纵轴标签
        for (int i = 0; i <= 3; i++)
        {
            var y = h - h * i / 3.0;
            ChartCanvas.Children.Add(new Line
            {
                X1 = 0,
                Y1 = y,
                X2 = w,
                Y2 = y,
                Stroke = gridBrush,
                StrokeThickness = 1
            });
            var label = new TextBlock
            {
                Text = $"{maxY * i / 3.0:F0}",
                FontSize = 10,
                Foreground = textBrush
            };
            Canvas.SetLeft(label, 0);
            Canvas.SetTop(label, Math.Max(0, y - 14));
            ChartCanvas.Children.Add(label);
        }

        // 折线
        var poly = new Polyline
        {
            Stroke = lineBrush,
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round
        };
        var area = new Polygon
        {
            Fill = new SolidColorBrush(ThemeManager.WithAlpha(((SolidColorBrush)lineBrush).Color, 0.16))
        };

        foreach (var (x, y) in points)
        {
            var px = 30 + (w - 40) * (x / maxX);
            var py = h - (h - 10) * (y / maxY);
            poly.Points.Add(new Point(px, py));
            area.Points.Add(new Point(px, py));
        }
        if (points.Count > 0)
        {
            var first = points.First();
            var last = points.Last();
            area.Points.Add(new Point(30 + (w - 40) * (last.x / maxX), h));
            area.Points.Add(new Point(30 + (w - 40) * (first.x / maxX), h));
        }
        ChartCanvas.Children.Add(area);
        ChartCanvas.Children.Add(poly);

        // 点
        foreach (var (x, y) in points)
        {
            var px = 30 + (w - 40) * (x / maxX);
            var py = h - (h - 10) * (y / maxY);
            var dot = new Ellipse { Width = 5, Height = 5, Fill = lineBrush };
            Canvas.SetLeft(dot, px - 2.5);
            Canvas.SetTop(dot, py - 2.5);
            ChartCanvas.Children.Add(dot);
        }

        // 横轴首尾标签
        if (labels.Count > 0)
        {
            var firstLabel = new TextBlock { Text = labels[0], FontSize = 10, Foreground = textBrush };
            Canvas.SetLeft(firstLabel, 26);
            Canvas.SetTop(firstLabel, h + 6);
            ChartCanvas.Children.Add(firstLabel);

            var lastLabel = new TextBlock { Text = labels[^1], FontSize = 10, Foreground = textBrush };
            Canvas.SetLeft(lastLabel, Math.Max(30, w - 30));
            Canvas.SetTop(lastLabel, h + 6);
            ChartCanvas.Children.Add(lastLabel);
        }
    }

    private string NameOf(long appId)
    {
        var g = _games.FirstOrDefault(x => x.AppId == appId);
        return g?.Name ?? "AppID " + appId;
    }

    // ───────── 成就 ─────────
    private async void FetchAch_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var key = App.Settings.Data.ApiKey;
        if (!Session.HasCookie && string.IsNullOrWhiteSpace(key))
        {
            AchHint.Text = "成就需要登录态（设置里的 Steam 网页 Cookie）或 API Key，去设置里弄一个。";
            return;
        }

        _busy = true;
        AchButton.IsEnabled = false;
        AchList.Children.Clear();

        var targets = _games
            .Where(g => _totalMinutes.TryGetValue(g.AppId, out var m) && m > 0)
            .OrderByDescending(g => _totalMinutes[g.AppId])
            .Take(30)
            .ToList();

        var results = new List<(long appId, int unlocked, int total)>();
        var gate = new SemaphoreSlim(4);
        var done = 0;

        var tasks = targets.Select(async g =>
        {
            await gate.WaitAsync();
            try
            {
                var (u, t) = Session.HasCookie
                    ? await Session.GetAchievementsAsync(g.AppId)
                    : await Achievements.GetAsync(g.AppId, key, SteamContext.SteamId64);
                if (t <= 0 && Session.HasCookie)
                    (u, t) = await Achievements.GetAsync(g.AppId, key, SteamContext.SteamId64);
                if (t > 0) lock (results) results.Add((g.AppId, u, t));
            }
            finally
            {
                gate.Release();
                Interlocked.Increment(ref done);
                if (done % 3 == 0)
                    Dispatcher.BeginInvoke(() => AchHint.Text = $"抓取中 {done}/{targets.Count}…");
            }
        });

        await Task.WhenAll(tasks);
        _ach = results.OrderByDescending(r => r.total == 0 ? 0 : (double)r.unlocked / r.total).ToArray();
        AchButton.IsEnabled = true;
        _busy = false;
        AchHint.Text = results.Count == 0 ? "这些游戏没有成就，或者接口没返回。" : $"完成 {results.Count} 个游戏的成就统计。";
        RenderAch();
    }

    private void RenderAch()
    {
        AchList.Children.Clear();
        foreach (var (appId, unlocked, total) in _ach)
        {
            var pct = total == 0 ? 0 : unlocked * 100.0 / total;

            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });

            var left = new StackPanel();
            left.Children.Add(new TextBlock
            {
                Text = NameOf(appId),
                FontSize = 12.5,
                Foreground = (Brush)Application.Current.Resources["TextPrimary"],
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var bar = new ProgressBar
            {
                Height = 5,
                Minimum = 0,
                Maximum = 100,
                Value = pct,
                Margin = new Thickness(0, 6, 10, 0),
                Foreground = (Brush)Application.Current.Resources["AccentBrush"],
                Background = (Brush)Application.Current.Resources["BorderSoft"],
                BorderThickness = new Thickness(0)
            };
            left.Children.Add(bar);
            row.Children.Add(left);

            var text = new TextBlock
            {
                Text = $"{unlocked}/{total}（{pct:F0}%）",
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["TextSecondary"],
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);

            AchList.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(9),
                Background = (Brush)Application.Current.Resources["HoverBg"],
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 2, 6, 2),
                Child = row
            });
        }
    }

    // ───────── 排名 ─────────
    private void BuildRank()
    {
        RankList.Children.Clear();
        var query = RankSearch.Text.Trim();
        var desc = RankSort.SelectedIndex == 0;

        var list = _games
            .Where(g => _totalMinutes.TryGetValue(g.AppId, out var m) && m > 0)
            .Where(g => string.IsNullOrEmpty(query) || g.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(g => _totalMinutes[g.AppId])
            .ToList();

        if (!desc) list.Reverse();

        var index = 1;
        foreach (var g in list)
        {
            var minutes = _totalMinutes[g.AppId];
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });

            var no = new TextBlock
            {
                Text = (desc ? index : list.Count - index + 1).ToString(),
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["TextSecondary"],
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(no);

            var name = new TextBlock
            {
                Text = g.Name,
                FontSize = 12.5,
                Foreground = (Brush)Application.Current.Resources["TextPrimary"],
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(name, 1);
            row.Children.Add(name);

            var time = new TextBlock
            {
                Text = minutes >= 60 ? $"{minutes / 60.0:F1} 小时" : $"{minutes} 分钟",
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["AccentBrush"],
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(time, 2);
            row.Children.Add(time);

            RankList.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = (Brush)Application.Current.Resources["HoverBg"],
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(0, 1, 6, 1),
                Child = row
            });
            index++;
        }

        if (list.Count == 0)
            RankList.Children.Add(new TextBlock
            {
                Text = "没有可统计的游戏。",
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["TextSecondary"],
                Margin = new Thickness(4, 8, 0, 0)
            });
    }

    private void RankSort_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) BuildRank();
    }

    private void RankSearch_Changed(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) BuildRank();
    }

    private static IEnumerable<T> FindChildren<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T hit) yield return hit;
            foreach (var deeper in FindChildren<T>(child)) yield return deeper;
        }
    }
}
