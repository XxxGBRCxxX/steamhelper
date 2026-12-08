using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SteamHelper;

/// <summary>
/// 游戏挂机（9.7.0 多游戏版）。
///
/// 参考 Watt Toolkit 的做法：让它挂着 = 让 Steam 认为游戏在跑，
/// 所以「启动一次游戏」就够了，不需要往游戏里注入任何东西；
/// 区别是这里允许**同时挂多个**：每个游戏一个会话，各自计时、各自检测进程。
///
/// 三条分寸：
///  · 启动走 steam://rungameid，和手动点「开始游戏」是同一条路，不伪造在线状态；
///  · 挂机期间按住系统不睡眠、不熄屏（ES_CONTINUOUS），停止时立刻松开；
///  · 只按「游戏安装目录前缀」认自家进程，绝不按名字乱杀（Unity 游戏常带 CrashHandler）。
/// </summary>
public class IdlePage : UserControl, IRefreshable
{
    private sealed class Session
    {
        public long AppId { get; init; }
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        public DateTime StartedAt { get; init; } = DateTime.Now;
        public bool Alive { get; set; } = true;
        public bool Removed { get; set; }
        public Border? Row { get; set; }
        public TextBlock? Time { get; set; }
        public TextBlock? State { get; set; }
    }

    private readonly TextBox _search = new();
    private readonly ListBox _games = new();
    private readonly TextBox _manual = new();
    private readonly StackPanel _sessions = new();
    private readonly TextBlock _summary = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _history = new();
    private readonly Border _sessionsBorder;
    private readonly Border _emptyTip;
    private readonly DispatcherTimer _tick;
    private readonly List<Session> _list = new();

    private List<GameEntry> _installed = new();
    private bool _awake;

    public IdlePage()
    {
        _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _tick.Tick += (_, _) => Tick();

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var root = new StackPanel { Margin = new Thickness(0, 4, 10, 16), MaxWidth = 940, HorizontalAlignment = HorizontalAlignment.Left };

        root.Children.Add(new TextBlock
        {
            Text = "游戏挂机",
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary")
        });
        root.Children.Add(new TextBlock
        {
            Text = "同时挂多个游戏：在下面勾选（或按住 Ctrl 多选），点「加入挂机」就行。挂机期间系统不会睡眠、不会熄屏。",
            FontSize = 11.5,
            Foreground = Res("TextSecondary"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0)
        });

        // ── 选游戏 ──
        var pickCard = new Border
        {
            Style = Application.Current.TryFindResource("Card") as Style,
            Margin = new Thickness(0, 14, 0, 0),
            Padding = new Thickness(14)
        };
        var pickPanel = new StackPanel();

        var searchRow = new DockPanel { LastChildFill = true };
        _search.Style = Application.Current.TryFindResource("SearchBox") as Style;
        _search.Tag = "搜索游戏名或 appid";
        _search.Width = 260;
        _search.Margin = new Thickness(0, 0, 10, 0);
        _search.TextChanged += (_, _) => FilterGames();
        searchRow.Children.Add(new TextBlock
        {
            Text = "找游戏",
            FontSize = 11.5,
            Foreground = Res("TextSecondary"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        });
        searchRow.Children.Add(_search);
        pickPanel.Children.Add(searchRow);

        var listRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 10, 0, 0) };
        _games.SelectionMode = SelectionMode.Extended;
        _games.Height = 170;
        _games.Margin = new Thickness(0, 0, 10, 0);
        _games.BorderThickness = new Thickness(0);
        _games.Background = Brushes.Transparent;
        _games.FontSize = 12;
        _games.MouseDoubleClick += (_, _) => AddSelected();
        listRow.Children.Add(_games);

        var addSide = new StackPanel { Width = 150, VerticalAlignment = VerticalAlignment.Top };
        var addBtn = MakeButton("加入挂机", true);
        addBtn.Height = 34;
        addBtn.Margin = new Thickness(0, 0, 0, 8);
        addBtn.Click += (_, _) => AddSelected();
        addSide.Children.Add(addBtn);
        addSide.Children.Add(new TextBlock
        {
            Text = "可多选：勾选多个或按住 Ctrl 点。双击也能加。",
            FontSize = 10.5,
            Foreground = Res("TextSecondary"),
            TextWrapping = TextWrapping.Wrap
        });
        listRow.Children.Add(addSide);
        pickPanel.Children.Add(listRow);

        var manualRow = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 10, 0, 0) };
        _manual.Style = Application.Current.TryFindResource("SearchBox") as Style;
        _manual.Tag = "直接填 appid";
        _manual.Width = 160;
        _manual.Margin = new Thickness(0, 0, 8, 0);
        _manual.KeyDown += (_, e) => { if (e.Key == Key.Enter) AddManual(); };
        var manualBtn = MakeButton("按 appid 挂机", false);
        manualBtn.Click += (_, _) => AddManual();
        manualRow.Children.Add(_manual);
        manualRow.Children.Add(manualBtn);
        pickPanel.Children.Add(manualRow);

        pickCard.Child = pickPanel;
        root.Children.Add(pickCard);

        // ── 正在挂 ──
        _summary.Text = "还没有挂机的游戏。";
        _summary.FontSize = 12;
        _summary.Foreground = Res("TextSecondary");
        _summary.Margin = new Thickness(0, 16, 0, 6);
        root.Children.Add(_summary);

        _sessionsBorder = new Border
        {
            Style = Application.Current.TryFindResource("Card") as Style,
            Padding = new Thickness(10),
            Visibility = Visibility.Collapsed
        };
        _sessionsBorder.Child = _sessions;
        root.Children.Add(_sessionsBorder);

        _emptyTip = new Border
        {
            Background = Res("HoverBg"),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12, 14, 12)
        };
        _emptyTip.Child = new TextBlock
        {
            Text = "从上面选游戏加进来。挂机会真的启动游戏（和点「开始游戏」一样），所以游戏本身会占内存；" +
                   "挂完点「结束进程」，或者在游戏里正常退出都行。",
            FontSize = 11.5,
            Foreground = Res("TextSecondary"),
            TextWrapping = TextWrapping.Wrap
        };
        root.Children.Add(_emptyTip);

        var stopAll = MakeButton("全部停止", false);
        stopAll.Margin = new Thickness(0, 12, 0, 0);
        stopAll.Click += (_, _) => StopAll();
        root.Children.Add(stopAll);

        _status.FontSize = 11.5;
        _status.Foreground = Res("TextSecondary");
        _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(0, 8, 0, 0);
        root.Children.Add(_status);

        // ── 历史 ──
        root.Children.Add(new TextBlock
        {
            Text = "最近挂过",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary"),
            Margin = new Thickness(0, 22, 0, 6)
        });
        _history.FontSize = 11.5;
        _history.Foreground = Res("TextSecondary");
        _history.TextWrapping = TextWrapping.Wrap;
        root.Children.Add(_history);

        scroll.Content = root;
        Content = scroll;

        Loaded += (_, _) => { if (_installed.Count == 0) LoadGames(); RenderHistory(); };
        Unloaded += (_, _) => { /* 页面切走不停挂机，计时器继续跑 */ };
    }

    public void Refresh()
    {
        if (_installed.Count == 0) LoadGames();
        RenderHistory();
    }

    private void LoadGames()
    {
        _installed = LibraryService.LoadAll()
            .Where(g => g.Installed && g.AppId > 0)
            .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        FilterGames();
    }

    private void FilterGames()
    {
        var key = (_search.Text ?? "").Trim();
        var shown = _installed
            .Where(g => key.Length == 0
                        || g.Name.Contains(key, StringComparison.OrdinalIgnoreCase)
                        || g.AppId.ToString().Contains(key))
            .ToList();
        var previous = _games.SelectedItems.Cast<string>().ToList();
        _games.ItemsSource = shown.Select(g => $"{g.Name}（{g.AppId}）").ToList();
        _games.Tag = shown;
        if (_games.Items.Count == 1) _games.SelectedIndex = 0;
        _ = previous;
    }

    private List<GameEntry> SelectedGames()
    {
        var shown = _games.Tag as List<GameEntry> ?? new List<GameEntry>();
        var picked = new List<GameEntry>();
        foreach (var idx in _games.SelectedItems.Cast<object>())
        {
            var i = _games.Items.IndexOf(idx);
            if (i >= 0 && i < shown.Count) picked.Add(shown[i]);
        }
        return picked;
    }

    private void AddSelected()
    {
        var picked = SelectedGames();
        if (picked.Count == 0)
        {
            // 没勾就直接按当前高亮那一条算，减少「点了没反应」的困惑
            if (_games.SelectedIndex >= 0) picked = SelectedGames();
            if (picked.Count == 0) { _status.Text = "先在列表里选一个游戏（可以多选）。"; return; }
        }
        StartSessions(picked);
    }

    private void AddManual()
    {
        var text = (_manual.Text ?? "").Trim();
        if (!long.TryParse(text, out var appId) || appId <= 0)
        {
            // 允许直接粘名字
            var byName = _installed.FirstOrDefault(g => g.Name.Equals(text, StringComparison.OrdinalIgnoreCase));
            if (byName == null) { _status.Text = "appid 要是数字；填名字得和库里完全一致。"; return; }
            StartSessions(new List<GameEntry> { byName });
            return;
        }
        var game = _installed.FirstOrDefault(g => g.AppId == appId);
        StartSessions(new List<GameEntry>
        {
            game ?? new GameEntry { AppId = appId, Name = "appid " + appId, Installed = true }
        });
    }

    private void StartSessions(List<GameEntry> games)
    {
        var started = 0;
        foreach (var g in games)
        {
            if (_list.Any(s => !s.Removed && s.AppId == g.AppId))
            {
                _status.Text = "「" + g.Name + "」已经在挂了。";
                continue;
            }
            try
            {
                SteamContext.LaunchGame(g.AppId);
                var s = new Session { AppId = g.AppId, Name = g.Name, Path = g.Path ?? "" };
                AddRow(s);
                _list.Add(s);
                started++;
            }
            catch (Exception ex)
            {
                _status.Text = "启动「" + g.Name + "」失败：" + ex.Message;
            }
        }

        if (started > 0)
        {
            KeepAwake(true);
            if (!_tick.IsEnabled) _tick.Start();
            _status.Text = "已加入 " + started + " 个游戏，正在等它们起来（Steam 启动会慢几秒）。";
        }
        RenderSummary();
    }

    private void AddRow(Session s)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel();
        left.Children.Add(new TextBlock
        {
            Text = s.Name,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        s.Time = new TextBlock { Text = "0 秒", FontSize = 11, Foreground = Res("TextSecondary") };
        left.Children.Add(s.Time);
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        s.State = new TextBlock
        {
            Text = "启动中…",
            FontSize = 11,
            Foreground = Res("TextSecondary"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 12, 0)
        };
        Grid.SetColumn(s.State, 1);
        grid.Children.Add(s.State);

        var kill = MakeSmallButton("结束进程");
        kill.Click += (_, _) => KillSession(s);
        var remove = MakeSmallButton("移除");
        remove.Margin = new Thickness(6, 0, 0, 0);
        remove.Click += (_, _) => RemoveSession(s);
        var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        btns.Children.Add(kill);
        btns.Children.Add(remove);
        Grid.SetColumn(btns, 2);
        grid.Children.Add(btns);

        s.Row = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = Res("HoverBg"),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 5),
            Child = grid
        };
        _sessions.Children.Add(s.Row);
        _sessionsBorder.Visibility = Visibility.Visible;
        _emptyTip.Visibility = Visibility.Collapsed;
    }

    private void Tick()
    {
        foreach (var s in _list.Where(x => !x.Removed))
        {
            var span = DateTime.Now - s.StartedAt;
            if (s.Time != null) s.Time.Text = Duration(span);

            if (!s.Alive) continue;
            if (GameProcessAlive(s))
            {
                if (s.State != null)
                {
                    s.State.Text = "运行中";
                    s.State.Foreground = Res("TextPrimary");
                }
            }
            else if (span.TotalSeconds > 20)
            {
                s.Alive = false;
                if (s.State != null)
                {
                    s.State.Text = "已退出";
                    s.State.Foreground = Res("TextSecondary");
                }
                AppendRecord(s);
            }
        }
        RenderSummary();
        if (!_list.Any(x => !x.Removed && x.Alive))
        {
            _tick.Stop();
            KeepAwake(false);
        }
    }

    private bool GameProcessAlive(Session s)
    {
        if (string.IsNullOrWhiteSpace(s.Path)) return false;
        var dir = s.Path.TrimEnd('\\') + "\\";
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    var file = p.MainModule?.FileName;
                    if (file != null && file.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch { }
            }
        }
        catch { }
        return false;
    }

    private void KillSession(Session s)
    {
        if (string.IsNullOrWhiteSpace(s.Path)) { _status.Text = "不知道「" + s.Name + "」装在哪，没法按目录找进程。"; return; }
        var dir = s.Path.TrimEnd('\\') + "\\";
        var killed = 0;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                var file = p.MainModule?.FileName;
                if (file == null || !file.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) continue;
                p.Kill(true);
                killed++;
            }
            catch { }
        }
        s.Alive = false;
        if (s.State != null) { s.State.Text = "已结束"; s.State.Foreground = Res("TextSecondary"); }
        AppendRecord(s);
        _status.Text = killed > 0 ? "已结束「" + s.Name + "」的 " + killed + " 个进程。" : "「" + s.Name + "」没找到在跑的进程，可能已经退出了。";
        RenderSummary();
    }

    private void RemoveSession(Session s)
    {
        if (s.Alive && s.Row != null)
        {
            _status.Text = "「" + s.Name + "」还在跑，先点「结束进程」再移除。";
            return;
        }
        s.Removed = true;
        if (s.Row != null) _sessions.Children.Remove(s.Row);
        _list.Remove(s);
        if (_list.Count == 0)
        {
            _sessionsBorder.Visibility = Visibility.Collapsed;
            _emptyTip.Visibility = Visibility.Visible;
        }
        RenderSummary();
    }

    private void StopAll()
    {
        var alive = _list.Where(x => !x.Removed && x.Alive).ToList();
        if (alive.Count == 0) { _status.Text = "现在没有在挂的游戏。"; return; }
        foreach (var s in alive) KillSessionSilently(s);
        _status.Text = "已停下 " + alive.Count + " 个游戏。";
        RenderSummary();
    }

    private void KillSessionSilently(Session s)
    {
        if (!string.IsNullOrWhiteSpace(s.Path))
        {
            var dir = s.Path.TrimEnd('\\') + "\\";
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    var file = p.MainModule?.FileName;
                    if (file != null && file.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) p.Kill(true);
                }
                catch { }
            }
        }
        s.Alive = false;
        if (s.State != null) { s.State.Text = "已结束"; s.State.Foreground = Res("TextSecondary"); }
        AppendRecord(s);
    }

    private void RenderSummary()
    {
        var active = _list.Where(x => !x.Removed && x.Alive).ToList();
        if (active.Count == 0)
        {
            _summary.Text = _list.Any(x => !x.Removed) ? "正在挂 0 个（列表里的都已经退出）。" : "还没有挂机的游戏。";
            return;
        }
        var oldest = active.Min(x => x.StartedAt);
        _summary.Text = "正在挂 " + active.Count + " 个 · 最早一个已挂 " + Duration(DateTime.Now - oldest);
    }

    private void AppendRecord(Session s)
    {
        var minutes = (int)Math.Max(1, (DateTime.Now - s.StartedAt).TotalMinutes);
        AppendRecord(s.AppId, s.Name, s.StartedAt, minutes);
    }

    private static string Duration(TimeSpan span)
    {
        if (span.TotalHours >= 1) return (int)span.TotalHours + " 小时 " + span.Minutes + " 分";
        if (span.TotalMinutes >= 1) return (int)span.TotalMinutes + " 分 " + span.Seconds + " 秒";
        return (int)span.TotalSeconds + " 秒";
    }

    // ── 历史 ─────────────────────────────────────────────────────────────

    private static string HistoryPath => Path.Combine(AppPaths.Root, "idle-history.json");

    private void AppendRecord(long appId, string name, DateTime at, int minutes)
    {
        try
        {
            var list = LoadRecords();
            list.Insert(0, new Record { AppId = appId, Name = name, At = at, Minutes = minutes });
            if (list.Count > 50) list.RemoveRange(50, list.Count - 50);
            File.WriteAllText(HistoryPath, JsonSerializer.Serialize(list, JsonOpts));
            RenderHistory();
        }
        catch { }
    }

    private static List<Record> LoadRecords()
    {
        try
        {
            if (!File.Exists(HistoryPath)) return new List<Record>();
            return JsonSerializer.Deserialize<List<Record>>(File.ReadAllText(HistoryPath), JsonOpts) ?? new List<Record>();
        }
        catch { return new List<Record>(); }
    }

    private void RenderHistory()
    {
        var list = LoadRecords();
        _history.Text = list.Count == 0
            ? "还没有记录。"
            : string.Join(Environment.NewLine,
                list.Take(12).Select(r => r.At.ToString("MM-dd HH:mm") + "　" + r.Name + "　挂了 " + r.Minutes + " 分钟"));
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private sealed class Record
    {
        public long AppId { get; set; }
        public string Name { get; set; } = "";
        public DateTime At { get; set; }
        public int Minutes { get; set; }
    }

    // ── 小部件 ───────────────────────────────────────────────────────────

    private static Brush Res(string key) =>
        Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;

    private static Button MakeButton(string text, bool primary)
    {
        return new Button
        {
            Content = text,
            FontSize = 12,
            Height = 30,
            MinWidth = 92,
            Style = Application.Current.TryFindResource(primary ? "PrimaryButton" : "GhostButton") as Style
        };
    }

    private static Button MakeSmallButton(string text)
    {
        return new Button
        {
            Content = text,
            FontSize = 11,
            Height = 24,
            Padding = new Thickness(8, 0, 8, 0),
            Style = Application.Current.TryFindResource("GhostButton") as Style
        };
    }

    // ── 系统唤醒 ─────────────────────────────────────────────────────────

    private void KeepAwake(bool on)
    {
        if (_awake == on) return;
        _awake = on;
        try
        {
            if (on) SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);
            else SetThreadExecutionState(ES_CONTINUOUS);
        }
        catch { }
    }

    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);
}
