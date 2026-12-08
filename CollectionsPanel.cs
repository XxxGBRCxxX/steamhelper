using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>三栏收藏管理：左收藏夹 / 中已在其中 / 右不在其中，带搜索与自动整理预览。</summary>
public partial class CollectionsPanel : UserControl
{
    private readonly Action? _onClose;
    private readonly StackPanel Root = new();
    private readonly List<GameEntry> _games;
    private CollectionsFile _file;
    private CollectionsFile? _snapshot;
    private string _selectedId = "";
    private int _coverBudget;   // 每次重绘允许解码的封面数：404 个游戏全解码会卡成幻灯片

    private readonly StackPanel _colList = new();
    private readonly HashSet<string> _collapsed = new() { "steam" };   // Steam 自带默认折叠
    private System.Windows.Point _dragStart;
    private readonly StackPanel _inList = new();
    private readonly StackPanel _outList = new();

    /// <summary>两栏互拖：拖进「已在其中」= 加入；拖进「不在其中」= 移出。</summary>
    private void WireDrop(StackPanel panel, bool add)
    {
        panel.AllowDrop = true;
        var normal = panel.Background;
        panel.DragEnter += (_, _) => { try { panel.Background = (Brush)Application.Current.Resources["AccentSoft"]; } catch { } };
        panel.DragLeave += (_, _) => { try { panel.Background = normal; } catch { } };
        panel.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(typeof(long)) ? System.Windows.DragDropEffects.Move : System.Windows.DragDropEffects.None;
            e.Handled = true;
        };
        panel.Drop += (_, e) =>
        {
            if (e.Data.GetData(typeof(long)) is not long appId) return;
            try
            {
                var c = _file.Collections.TryGetValue(_selectedId, out var cur) ? cur : null;
                if (c == null || c.IsReadOnly) return;
                if (add)
                {
                    if (!c.Added.Contains(appId)) c.Added.Add(appId);
                    c.Removed.Remove(appId);
                }
                else
                {
                    c.Added.Remove(appId);
                    if (!c.Removed.Contains(appId)) c.Removed.Add(appId);
                }
                RenderCollections();
                _status.Text = (add ? "已加入：现在在「" : "已移出：现在不在「") + c.Name + "」，记得点「保存到 Steam」。";
                Toast.Show(_status.Text, "ok", 5000);
            }
            catch (Exception ex) { Toast.Show("拖动失败：" + ex.Message, "error", 5000); }
            e.Handled = true;
        };
    }
    private readonly TextBox _colSearch = new();
    private readonly TextBox _inSearch = new();
    private readonly TextBox _outSearch = new();
    private readonly TextBlock _midTitle = new();
    private readonly ScrollViewer _inScroll = new();
    private readonly ScrollViewer _outScroll = new();
    private readonly ScrollViewer _colScroll = new();

    // 增量渲染：只画一屏多一点，滚到底再追加，避免一次建上万控件
    private List<GameEntry> _inView = new();
    private List<GameEntry> _outView = new();
    private int _inShown;
    private int _outShown;
    private const int BatchRows = 40;
    private readonly TextBlock _status = new();
    private readonly TextBlock _countIn = new();
    private readonly TextBlock _countOut = new();
    private int _colRowsShown = 80;
    private int _userColTotal;     // 左栏先画多少个收藏夹（309 个全画会卡）   // 每栏最多画多少行；点「显示更多」每次 +200

    // UserControl 没有 DialogBase 的那些辅助方法，这里补上
    private static TextBlock Text(string text, double size = 12, bool bold = false) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = (Brush)Application.Current.Resources["TextPrimary"]
    };

    private static TextBlock Muted(string text, double top = 0) => new()
    {
        Text = text,
        FontSize = 11,
        Margin = new Thickness(0, top, 0, 0),
        TextWrapping = TextWrapping.Wrap,
        Foreground = (Brush)Application.Current.Resources["TextSecondary"]
    };

    private static Button Primary(string text, Action click)
    {
        var b = new Button { Content = text, Style = (Style)Application.Current.Resources["PrimaryButton"], MinWidth = 110 };
        b.Click += (_, _) => click();
        return b;
    }

    private static Button Ghost(string text, Action click, double minWidth = 0)
    {
        var b = new Button { Content = text, Style = (Style)Application.Current.Resources["GhostButton"] };
        if (minWidth > 0) b.MinWidth = minWidth;
        b.Click += (_, _) => click();
        return b;
    }
    public CollectionsPanel(List<GameEntry> games, Action? onClose = null)
    {
        _onClose = onClose;
        Content = new ScrollViewer { Content = Root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _games = games;
        _file = CollectionsService.Load();

        // 顶部提示
        Root.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = (Brush)Application.Current.Resources["AccentSoft"],
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 12),
            Child = new TextBlock
            {
            Text = "改动先落在编辑区：点「保存到 Steam」才会写盘，Steam 正在运行时程序会自动关掉它、写完再拉起来。写入前会自动备份 cloud-storage。",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["TextPrimary"]
            }
        });

        var grid = new Grid { Height = 430 };   // 下面还有「显示模式 + 按钮」两行，三栏要让出高度
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // 左：收藏夹
        var left = new DockPanel();
        var leftHead = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        leftHead.Children.Add(Text("收藏夹", 13, true));
        _colSearch.Style = (Style)Application.Current.Resources["SearchBox"];
        _colSearch.Height = 30;
        _colSearch.Tag = "搜索收藏夹";
        _colSearch.TextChanged += (_, _) => RenderCollections();
        leftHead.Children.Add(_colSearch);
        DockPanel.SetDock(leftHead, Dock.Top);
        left.Children.Add(leftHead);
        _colScroll.Content = _colList;
        _colScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        // 滚到底部附近自动多画 200 个收藏夹（不再需要点「显示更多」）
        _colScroll.ScrollChanged += (_, _) =>
        {
            try
            {
                if (_colScroll.ExtentHeight - _colScroll.VerticalOffset - _colScroll.ViewportHeight > 120) return;
                if (_userColTotal <= _colRowsShown) return;
                _colRowsShown += 200;
                RenderCollections();
            }
            catch { }
        };
        left.Children.Add(_colScroll);
        // 中：已在其中
        var mid = new DockPanel();
        var midHead = new StackPanel { Margin = new Thickness(12, 0, 0, 8) };
        midHead.Children.Add(_midTitle);
        _midTitle.Text = "该收藏夹里的游戏";
        _midTitle.FontSize = 13;
        _midTitle.FontWeight = FontWeights.SemiBold;
        _midTitle.Foreground = (Brush)Application.Current.Resources["TextPrimary"];
        _inSearch.Style = (Style)Application.Current.Resources["SearchBox"];
        _inSearch.Height = 30;
        _inSearch.Margin = new Thickness(0, 8, 0, 0);
        _inSearch.Tag = "在收藏夹中搜索";
        _inSearch.TextChanged += (_, _) => RenderGames();
        midHead.Children.Add(_inSearch);
        midHead.Children.Add(_countIn);
        _countIn.FontSize = 10.5;
        _countIn.Foreground = (Brush)Application.Current.Resources["TextSecondary"];
        _countIn.Margin = new Thickness(0, 6, 0, 0);
        DockPanel.SetDock(midHead, Dock.Top);
        mid.Children.Add(midHead);
        _inScroll.Content = _inList;
        _inScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _inScroll.ScrollChanged += (_, _) => MaybeAppend(_inScroll, true);
        mid.Children.Add(_inScroll);
        WireDrop(_inList, add: true);
        WireDrop(_outList, add: false);

        // 右：不在其中
        var right = new DockPanel();
        var rightHead = new StackPanel { Margin = new Thickness(12, 0, 0, 8) };
        rightHead.Children.Add(Text("不在该收藏夹的游戏", 13, true));
        _outSearch.Style = (Style)Application.Current.Resources["SearchBox"];
        _outSearch.Height = 30;
        _outSearch.Margin = new Thickness(0, 8, 0, 0);
        _outSearch.Tag = "搜索可添加的游戏";
        _outSearch.TextChanged += (_, _) => RenderGames();
        rightHead.Children.Add(_outSearch);
        rightHead.Children.Add(_countOut);
        _countOut.FontSize = 10.5;
        _countOut.Foreground = (Brush)Application.Current.Resources["TextSecondary"];
        _countOut.Margin = new Thickness(0, 6, 0, 0);
        DockPanel.SetDock(rightHead, Dock.Top);
        right.Children.Add(rightHead);
        _outScroll.Content = _outList;
        _outScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _outScroll.ScrollChanged += (_, _) => MaybeAppend(_outScroll, false);
        right.Children.Add(_outScroll);

        Grid.SetColumn(left, 0);
        Grid.SetColumn(mid, 2);
        Grid.SetColumn(right, 4);
        grid.Children.Add(left);
        grid.Children.Add(mid);
        grid.Children.Add(right);

        var sep1 = new Border { Width = 1, Background = (Brush)Application.Current.Resources["BorderSoft"], Margin = new Thickness(0, 0, 0, 0) };
        var sep2 = new Border { Width = 1, Background = (Brush)Application.Current.Resources["BorderSoft"] };
        Grid.SetColumn(sep1, 1);
        Grid.SetColumn(sep2, 3);
        grid.Children.Add(sep1);
        grid.Children.Add(sep2);

        Root.Children.Add(grid);

        _status.Text = SteamContext.IsRunning
            ? "Steam 正在运行：可以编辑，但保存会被覆盖，建议先退出 Steam。"
            : "Steam 未运行，可以安全写入。";
        _status.FontSize = 11.5;
        _status.Foreground = (Brush)Application.Current.Resources["TextSecondary"];
        _status.Margin = new Thickness(0, 10, 0, 0);
        _status.TextWrapping = TextWrapping.Wrap;
        Root.Children.Add(_status);

        // 8 个按钮改 4 列等宽网格：原来 WrapPanel 会按文字长短折行，两行宽度对不齐
        var buttons = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(Primary("保存到 Steam", () => SaveToSteam()));
        buttons.Children.Add(Ghost("保存并重启 Steam", SaveAndRestart));
        buttons.Children.Add(Ghost("从 Steam 重新读取", Reload));
        buttons.Children.Add(Ghost("新建收藏夹", CreateCollection));
        buttons.Children.Add(Ghost("导出 JSON", () =>
        {
            var path = CollectionsService.Export(_file);
            MessageBox.Show("已导出：\n" + path, "导出");
        }));
        buttons.Children.Add(Ghost("导入 JSON", Import));
        buttons.Children.Add(Ghost("自动整理", AutoOrganize));
        buttons.Children.Add(Ghost("撤销整理", Undo));
        var density = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        density.Children.Add(new TextBlock
        {
            Text = "游戏行显示：",
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            Foreground = (Brush)Application.Current.Resources["TextSecondary"]
        });
        var detailed = new RadioButton { Content = "详细（封面 + 名字 + 时长）", Style = (Style)Application.Current.Resources["Chip"], GroupName = "density", IsChecked = App.Settings.Data.CollectionsDetailed, Margin = new Thickness(0, 0, 8, 0) };
        var compact = new RadioButton { Content = "简洁（只有名字）", Style = (Style)Application.Current.Resources["Chip"], GroupName = "density", IsChecked = !App.Settings.Data.CollectionsDetailed };
        detailed.Checked += (_, _) => { App.Settings.Data.CollectionsDetailed = true; App.Settings.Save(); RenderGames(); };
        compact.Checked += (_, _) => { App.Settings.Data.CollectionsDetailed = false; App.Settings.Save(); RenderGames(); };
        density.Children.Add(detailed);
        density.Children.Add(compact);
        Root.Children.Add(density);
        foreach (var b in buttons.Children.OfType<Button>())
        {
            b.Margin = new Thickness(0, 0, 6, 6);
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        Root.Children.Add(buttons);

        RenderCollections();
    }

    // ───────── 左：收藏夹 ─────────
    private void RenderCollections()
    {
        _colList.Children.Clear();
        var filter = _colSearch.Text.Trim();

        var items = _file.Collections.Values
            .Where(c => string.IsNullOrEmpty(filter) || c.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => c.IsBuiltin).ThenBy(c => c.Name, StringComparer.CurrentCulture)
            .ToList();

        if (items.Count == 0)
        {
            _colList.Children.Add(Muted("没有匹配的收藏夹。", 6));
            _selectedId = "";
            RenderGames();
            return;
        }

        if (string.IsNullOrEmpty(_selectedId) || !_file.Collections.ContainsKey(_selectedId))
            _selectedId = items[0].Id;

        // 分组折叠：Steam 自带默认收起，我的收藏默认展开
        bool sectionOpen(string key) => !_collapsed.Contains(key) || filter.Length > 0;

        void Section(string title, string key, int count)
        {
            var open = sectionOpen(key);
            var head = new Button
            {
                Style = (Style)Application.Current.Resources["GhostButton"],
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(4, 2, 8, 2),
                Margin = new Thickness(0, 8, 0, 2),
                Content = (open ? "▾ " : "▸ ") + title + $"（{count}）"
            };
            head.Click += (_, _) =>
            {
                if (_collapsed.Contains(key)) _collapsed.Remove(key);
                else _collapsed.Add(key);
                RenderCollections();
            };
            _colList.Children.Add(head);
        }

        var steamOwned = items.Where(c => c.IsBuiltin || c.IsFilter).ToList();
        var userOwned = items.Where(c => !c.IsBuiltin && !c.IsFilter).ToList();
        _userColTotal = userOwned.Count;

        if (steamOwned.Count > 0)
        {
            Section("Steam 自带", "steam", steamOwned.Count);
            if (sectionOpen("steam")) foreach (var c in steamOwned) AddCollectionRow(c);
        }

        if (userOwned.Count > 0)
        {
            Section("我的收藏", "mine", userOwned.Count);
            if (sectionOpen("mine"))
            {
                // 自动折叠：名字带顺序前缀（A · / 1 · ）时，按前缀再收一层，一眼看出「先大分类、再组合」
                var grouped = App.Settings.Data.AutoCollapsePrefix
                    ? userOwned.GroupBy(c => PrefixKey(c.Name)).OrderBy(g => g.Key, StringComparer.CurrentCulture).ToList()
                    : null;

                if (grouped == null || grouped.All(g => g.Key.Length == 0))
                {
                    foreach (var c in userOwned.Take(_colRowsShown)) AddCollectionRow(c);
                }
                else
                {
                    foreach (var g in grouped)
                    {
                        if (g.Key.Length == 0) { foreach (var c in g.Take(_colRowsShown)) AddCollectionRow(c); continue; }
                        Section("前缀 " + g.Key, "prefix:" + g.Key, g.Count());
                        if (sectionOpen("prefix:" + g.Key)) foreach (var c in g.Take(_colRowsShown)) AddCollectionRow(c);
                    }
                }
                }
        }

        // 收藏夹太多时给个「显示更多」，避免一次画几百行（309 个夹子全画会卡死界面）
        if (userOwned.Count > _colRowsShown)
        {
            var more = new Button
            {
                Content = $"显示更多收藏夹（还有 {userOwned.Count - _colRowsShown} 个）",
                Style = (Style)Application.Current.Resources["GhostButton"],
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 6, 0, 0)
            };
            more.Click += (_, _) => { _colRowsShown += 200; RenderCollections(); };
            _colList.Children.Add(more);
        }

        RenderGames();
    }

    /// <summary>商店缓存里没有名字的 appid，异步取一次详情并回填到界面。</summary>
    private async void ResolveNameAsync(long appId, Action onDone)
    {
        try
        {
            var d = await StoreService.GetAsync(appId);
            if (d.Loaded && !string.IsNullOrWhiteSpace(d.Name)) onDone();
        }
        catch
        {
            // 取不到就保持 AppID
        }
    }
    /// <summary>名字开头的顺序前缀（A · / 1 · ），没有就回空串。</summary>
    private static string PrefixKey(string name)
    {
        var m = System.Text.RegularExpressions.Regex.Match(name ?? "", @"^\\s*([A-Za-z]|\\d{1,2})\\s*·");
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : "";
    }

    private void AddCollectionRow(SteamCollection c)
    {
        var selected = c.Id == _selectedId;
        var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var btn = new Button
        {
            Style = (Style)Application.Current.Resources["GhostButton"],
            HorizontalContentAlignment = HorizontalAlignment.Left,
            BorderBrush = Brushes.Transparent,
            Background = selected ? (Brush)Application.Current.Resources["SelectedBg"] : Brushes.Transparent,
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = c.Name, FontSize = 12.5, Foreground = (Brush)Application.Current.Resources["TextPrimary"], TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = c.Name },
                    new TextBlock
                    {
                        Text = c.KindText,
                        FontSize = 10.5,
                        Foreground = (Brush)Application.Current.Resources["TextSecondary"]
                    }
                }
            }
        };
        btn.Click += (_, _) =>
        {
            _selectedId = c.Id;
            RenderCollections();
        };

        if (!c.IsReadOnly)
        {
            // 拖动合并：拖到另一个收藏夹上 → 合并条目、删掉被拖的那个
            btn.AllowDrop = true;
            System.Windows.Point dragStart = default;
            btn.PreviewMouseLeftButtonDown += (_, e) => dragStart = e.GetPosition(btn);
            btn.PreviewMouseMove += (_, e) =>
            {
                if (e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) return;
                var now = e.GetPosition(btn);
                if (Math.Abs(now.X - dragStart.X) < 12 && Math.Abs(now.Y - dragStart.Y) < 12) return;
                btn.Opacity = 0.45;
                btn.GiveFeedback += (_, __) => DragGhost.FollowNow();
                DragGhost.Show("合并：" + c.Name, Window.GetWindow(this));
                try { System.Windows.DragDrop.DoDragDrop(btn, c.Id, System.Windows.DragDropEffects.Move); } catch { }
                btn.Opacity = 1.0;
                DragGhost.Hide();
            };
            btn.DragOver += (_, e) =>
            {
                var draggable = e.Data.GetDataPresent(typeof(long)) || e.Data.GetDataPresent(typeof(string));
                if (draggable)
                {
                    try { btn.Background = (Brush)Application.Current.Resources["AccentSoft"]; } catch { }
                }
                e.Effects = e.Data.GetDataPresent(typeof(long)) ? System.Windows.DragDropEffects.Copy
                        : e.Data.GetDataPresent(typeof(string)) ? System.Windows.DragDropEffects.Move
                        : System.Windows.DragDropEffects.None;
                e.Handled = true;
            };
            btn.DragLeave += (_, _) =>
            {
                try
                {
                    btn.Background = selected ? (Brush)Application.Current.Resources["SelectedBg"] : Brushes.Transparent;
                }
                catch { }
            };

            btn.Drop += (_, e) =>
            {
                // 拖进来的是游戏 → 加入这个收藏夹
                if (e.Data.GetData(typeof(long)) is long droppedApp)
                {
                    AddGameTo(c, droppedApp);
                    e.Handled = true;
                    return;
                }

                if (e.Data.GetData(typeof(string)) is not string fromId || fromId == c.Id) return;
            void AddGameTo(SteamCollection target, long appId)
            {
                try
                {
                    if (target.IsReadOnly) return;
                    if (!target.Added.Contains(appId)) target.Added.Add(appId);
                    target.Removed.Remove(appId);
                    _selectedId = target.Id;
                    RenderCollections();
                    _status.Text = $"已把游戏加入「{target.Name}」。记得点「保存到 Steam」。";
                    Toast.Show(_status.Text, "ok", 5000);
                }
                catch (Exception ex) { Toast.Show("加入失败：" + ex.Message, "error", 5000); }
            }

                MergeInto(fromId, c.Id);

        void MergeInto(string fromId, string toId)
            {
                try
                {
                    var from = _file.Collections.Values.FirstOrDefault(x => x.Id == fromId);
                    var to = _file.Collections.Values.FirstOrDefault(x => x.Id == toId);
                    if (from == null || to == null || to.IsReadOnly) return;

                    // 合并前二次确认：合并会删掉被拖的那个收藏夹，不能撤销
                    var ask = "把「" + from.Name + "」合并进「" + to.Name + "」吗？" + Environment.NewLine + Environment.NewLine
                            + "· 两边条目取并集并去重" + Environment.NewLine
                            + "· 「" + from.Name + "」会被删除" + Environment.NewLine + Environment.NewLine
                            + "保存前还能用「撤销整理」找回。";
                    if (System.Windows.MessageBox.Show(ask, "合并收藏夹",
                            System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question) != System.Windows.MessageBoxResult.Yes)
                        return;
                    // 快照必须在改动**之前**做深拷贝：过去 _snapshot = _file（同一个对象），
                    // 「撤销整理」等于把当前状态赋给自己，用户丢掉整理前的收藏。
                    _snapshot = DeepClone(_file);

                    foreach (var gid in from.Added) if (!to.Added.Contains(gid)) to.Added.Add(gid);
                    // 不合并 Removed：把 A 的「排除名单」灌进 B，B 里本来该出现的游戏会被排除，
                    // 合并后 B 反而少了游戏。
                    from.Added.Clear();
                    _file.Collections.Remove(from.Id);
                    _selectedId = to.Id;
                    RenderCollections();
                    _status.Text = $"已把「{from.Name}」合并进「{to.Name}」。记得点「保存到 Steam」。";
                    Toast.Show(_status.Text, "ok", 6000);
                }
                catch (Exception ex)
                {
                    Toast.Show("合并失败：" + ex.Message, "error", 6000);
                }
            }
                e.Handled = true;
            };
        }

        row.Children.Add(btn);

        if (!c.IsReadOnly)
        {
            var del = Ghost("删", () =>
            {
                if (MessageBox.Show($"删除收藏夹「{c.Name}」？", "删除", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
                _file.Collections.Remove(c.Id);
                _selectedId = "";
                RenderCollections();
            }, 34);
            Grid.SetColumn(del, 1);
            row.Children.Add(del);
        }

        _colList.Children.Add(row);
    }

    // ───────── 中 / 右：游戏 ─────────
    private bool _renderGamesQueued;

    /// <summary>深拷贝：撤销快照必须是一份独立副本，否则「撤销」等于把当前状态赋给自己。</summary>
    private static CollectionsFile DeepClone(CollectionsFile f)
    {
        var copy = new CollectionsFile { FromSteam = f.FromSteam };
        foreach (var id in f.LoadedIds) copy.LoadedIds.Add(id);
        foreach (var kv in f.Collections)
        {
            var c = kv.Value;
            copy.Collections[kv.Key] = new SteamCollection
            {
                Id = c.Id,
                Name = c.Name,
                Deleted = c.Deleted,
                IsFilter = c.IsFilter,
                Added = new List<long>(c.Added),
                Removed = new List<long>(c.Removed)
            };
        }
        return copy;
    }

    /// <summary>合并重复调用：一次切换会连着触发好几次，只画最后一帧。</summary>
    private void QueueRenderGames()
    {
        if (_renderGamesQueued) return;
        _renderGamesQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _renderGamesQueued = false;
            try { RenderGames(); } catch { }
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void RenderGames()
    {
        _coverBudget = 20;
        _inList.Children.Clear();
        _outList.Children.Clear();
        _inShown = 0;
        _outShown = 0;

        if (string.IsNullOrEmpty(_selectedId) || !_file.Collections.TryGetValue(_selectedId, out var c))
        {
            _midTitle.Text = "该收藏夹里的游戏";
            _inList.Children.Add(Muted("先选一个收藏夹。", 6));
            _countIn.Text = "";
            _countOut.Text = "";
            _inView = new List<GameEntry>();
            _outView = new List<GameEntry>();
            return;
        }

        _midTitle.Text = c.Name;

        if (c.IsReadOnly)
        {
            _inList.Children.Add(Muted(c.IsBuiltin
                ? "Steam 内置收藏，由客户端维护，这里只展示。"
                : "这是智能筛选收藏（按规则自动生成），没有静态成员，改规则请在 Steam 里操作。", 6));
            _countIn.Text = "";
            _countOut.Text = "";
            return;
        }

        var inIds = new HashSet<long>(c.Added);
        var inFilter = _inSearch.Text.Trim();
        var outFilter = _outSearch.Text.Trim();

        _inView = _games.Where(g => inIds.Contains(g.AppId))
            .Where(g => string.IsNullOrEmpty(inFilter) || g.Name.Contains(inFilter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(g => g.Name, StringComparer.CurrentCulture).ToList();

        _outView = _games.Where(g => !inIds.Contains(g.AppId))
            .Where(g => string.IsNullOrEmpty(outFilter) || g.Name.Contains(outFilter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(g => g.Name, StringComparer.CurrentCulture).ToList();

        // 收藏里有、库列表里没有的 appid（未安装且没 API Key 时常见）也当条目显示
        var shownIds = new HashSet<long>(_inView.Select(g => g.AppId));
        var knownIds = new HashSet<long>(_games.Select(g => g.AppId));
        foreach (var id in c.Added.Where(id => !shownIds.Contains(id) && !knownIds.Contains(id)))
        {
            var cachedName = StoreService.GetCached(id)?.Name;
            _inView.Add(new GameEntry
            {
                AppId = id,
                Name = string.IsNullOrWhiteSpace(cachedName) ? $"未知条目（AppID {id}）" : cachedName
            });
        }

        AppendIn();
        AppendOut();
        UpdateCounts(c);
    }

    /// <summary>左中栏追加一批（滚到底时由 ScrollChanged 调用）。</summary>
    private void AppendIn()
    {
        try
        {
            var c = _file.Collections.TryGetValue(_selectedId, out var cur) ? cur : null;
            if (c == null) return;

            var end = Math.Min(_inView.Count, _inShown + BatchRows);
            for (var i = _inShown; i < end; i++)
            {
                var g = _inView[i];
                _inList.Children.Add(GameRow(g, "移出", () =>
                {
                    CollectionsService.RemoveGame(_file, c.Id, g.AppId);
                    RenderGames();
                    RenderCollections();
                }));
            }
            _inShown = end;
            if (_inView.Count == 0) _inList.Children.Add(Muted("还没有游戏。", 6));
        }
        catch (Exception ex) { App.LogError(ex, "CollectionsPanel.AppendIn"); }
    }

    /// <summary>右栏追加一批。</summary>
    private void AppendOut()
    {
        try
        {
            var c = _file.Collections.TryGetValue(_selectedId, out var cur) ? cur : null;
            if (c == null) return;

            var end = Math.Min(_outView.Count, _outShown + BatchRows);
            for (var i = _outShown; i < end; i++)
            {
                var g = _outView[i];
                _outList.Children.Add(GameRow(g, "加入", () =>
                {
                    CollectionsService.AddGame(_file, c.Id, g.AppId);
                    RenderGames();
                    RenderCollections();
                }));
            }
            _outShown = end;
            if (_outView.Count == 0) _outList.Children.Add(Muted("没有可添加的游戏。", 6));
        }
        catch (Exception ex) { App.LogError(ex, "CollectionsPanel.AppendOut"); }
    }

    /// <summary>滚到接近底部就再追加一批，等于"按需加载"，不建全量控件。</summary>
    private void MaybeAppend(ScrollViewer scroll, bool inColumn)
    {
        try
        {
            if (scroll.ExtentHeight - scroll.VerticalOffset - scroll.ViewportHeight > 120) return;
            if (inColumn)
            {
                if (_inShown >= _inView.Count) return;
                AppendIn();
            }
            else
            {
                if (_outShown >= _outView.Count) return;
                AppendOut();
            }
            UpdateCounts(_file.Collections.TryGetValue(_selectedId, out var c) ? c : null);
        }
        catch { }
    }

    private void UpdateCounts(SteamCollection? c)
    {
        if (c == null) return;
        _countIn.Text = $"共 {_inView.Count} 个（已显示 {_inShown}，向下滚动继续）";
        _countOut.Text = $"共 {_outView.Count} 个可添加（已显示 {_outShown}，向下滚动继续）";
    }

    private static string PlaytimeText(int minutes)
    {
        if (minutes <= 0) return "未玩过";
        if (minutes < 60) return $"{minutes} 分钟";
        var hours = minutes / 60.0;
        return hours < 10 ? $"{hours:F1} 小时" : $"{hours:F0} 小时";
    }

    private Border GameRow(GameEntry g, string action, Action click)
    {
        var detailed = App.Settings.Data.CollectionsDetailed;

        var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        // 游戏行可以拖起：拖到左侧某个收藏夹上就加入它
        row.Background = Brushes.Transparent;
        row.PreviewMouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(row);
        row.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) return;
            var start = _dragStart;
            var now = e.GetPosition(row);
            if (Math.Abs(now.X - start.X) < 12 && Math.Abs(now.Y - start.Y) < 12) return;
            row.Opacity = 0.45;
            row.GiveFeedback += (_, __) => DragGhost.FollowNow();
            DragGhost.Show(g.Name, Window.GetWindow(this));
            try { System.Windows.DragDrop.DoDragDrop(row, g.AppId, System.Windows.DragDropEffects.Copy); } catch { }
            row.Opacity = 1.0;
            DragGhost.Hide();
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                          // 封面
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });    // 名字 + 时长
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                          // 按钮

        var col = 0;

        if (detailed)
        {
            // 只给前 36 行解封面：剩下的先用占位块，避免为 400 多个游戏同步解码图片
            ImageSource? cover = null;
            if (_coverBudget > 0)
            {
                _coverBudget--;
                cover = CoverLoader.Load(g.AppId);
            }
            var icon = new Border
            {
                Width = 26,
                Height = 36,
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = (Brush)Application.Current.Resources["HoverBg"],
                ClipToBounds = true
            };
            if (cover != null)
                icon.Child = new Image { Source = cover, Stretch = Stretch.UniformToFill };
            Grid.SetColumn(icon, 0);
            row.Children.Add(icon);
            col = 1;
        }

        var stack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        stack.Children.Add(new TextBlock
        {
            Text = g.Name,
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"],
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = g.Name
        });
        if (detailed)
        {
            stack.Children.Add(new TextBlock
            {
                Text = PlaytimeText(g.PlaytimeMinutes),
                FontSize = 10.5,
                Foreground = (Brush)Application.Current.Resources["TextSecondary"]
            });
        }
        Grid.SetColumn(stack, col);
        row.Children.Add(stack);

        // 右键：统一菜单 + 本页特有的「移出 / 加入」
        row.MouseRightButtonUp += (_, e) =>
        {
            try
            {
                e.Handled = true;
                var opts = new GameContextMenu.Options
                {
                    AppId = g.AppId,
                    Name = g.Name,
                    InstallPath = g.Path,
                    Installed = g.Installed,
                    Owner = Window.GetWindow(this)
                };
                opts.Extra.Add((action + "当前收藏夹", click));

                var menu = GameContextMenu.Build(opts);
                menu.PlacementTarget = row;
                menu.IsOpen = true;
            }
            catch (Exception ex) { App.LogError(ex, "CollectionsPanel.GameMenu"); }
        };

        var btn = Ghost(action, () => { click(); }, 52);
        btn.Height = 26;
        Grid.SetColumn(btn, 2);   // 固定放第 3 列：简洁模式没有封面，按 col+1 会落进「名字」那一列的 Star 里被拉满
        row.Children.Add(btn);

        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = (Brush)Application.Current.Resources["HoverBg"],
            Padding = new Thickness(8, 4, 8, 4),
            Margin = new Thickness(0, 1, 6, 1),
            Child = row
        };
    }

    // ───────── 操作 ─────────
    private bool _saved;

    /// <summary>写回失败时给一句可操作的建议，而不是只把异常消息甩给用户。</summary>
    private static string ExplainSaveFailure(string? message)
    {
        var msg = message ?? "";

        if (msg.Contains("denied", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("拒绝访问", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("Access", StringComparison.OrdinalIgnoreCase))
            return "没有写入权限。点左上角「以管理员重启」，或者直接关掉本程序后右键 exe →「以管理员身份运行」。";

        if (msg.Contains("being used", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("占用", StringComparison.OrdinalIgnoreCase))
            return "文件正被 Steam 占用。先完全退出 Steam（托盘图标也要退），再点一次「保存到 Steam」。";

        if (msg.Contains("cloud", StringComparison.OrdinalIgnoreCase))
            return "看起来是 Steam 云同步在覆盖。在 Steam 设置里临时关掉「Steam 云」再保存，之后可以再打开。";

        if (msg.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("找不到", StringComparison.OrdinalIgnoreCase))
            return "找不到 Steam 的收藏夹目录：确认 Steam 装在哪，或先在 Steam 里随便建一个收藏夹。";

        return "写入失败：" + msg;
    }
    private void SaveToSteam(bool silent = false)
    {
        // Steam 开着会把自己的收藏夹写回来覆盖我们的改动 —— 先关掉它，写完再拉起来
        var steamWasRunning = SteamContext.IsRunning;
        if (steamWasRunning)
        {
            _status.Text = "Steam 正在运行，先自动关掉它再写入…";
            // 顺序很重要：先硬杀所有 Steam 进程（含 steamwebhelper / gameoverlayui），
            // 等它们真的消失，再修注册表权限，最后才启动 —— 否则新进程一起来又拿不到 Valve 键。
            foreach (var name in new[] { "steam", "steamwebhelper", "steamservice", "gameoverlayui" })
            {
                foreach (var proc in System.Diagnostics.Process.GetProcessesByName(name))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                }
            }

            for (var wait = 0; wait < 20; wait++)
            {
                // 只等 steam.exe 消失：steamwebhelper 会被 Steam 的看门狗立刻重新拉起，
                // 拿它当条件会永远等不到，最后超时判定「Steam 还在跑」而拒绝保存。
                if (System.Diagnostics.Process.GetProcessesByName("steam").Length == 0) break;
            }


            // 普通权限没杀干净（Steam 权限更高）就提权再杀一次，杀不掉也继续往下走，
            // 由 CollectionsService.Save 自己判断，不再这里直接放弃。
            // 完全杀死（不是软重启）：保存前必须确保 steam.exe 已退出，否则云同步会把文件写回去
            SteamHardRestart.KillSteam();
            for (var wait = 0; wait < 40 && SteamHardRestart.MainSteamRunning; wait++) System.Threading.Thread.Sleep(250);
        }

        App.Note("保存收藏夹到 Steam");
        var (ok, msg) = CollectionsService.Save(_file);

        if (steamWasRunning)
        {
            AccountService.StartSteam();
            msg += "（已自动关掉 Steam 再重新打开）";
        }
        _saved = ok;
        _status.Text = msg;
        if (ok) _status.Foreground = (Brush)Application.Current.Resources["AccentBrush"];
        Notifications.Add(ok ? "收藏已保存" : "收藏未保存", msg, ok ? "ok" : "error");

        if (silent) return;

        if (ok)
        {
            if (MessageBox.Show(msg + "\n\n现在重启 Steam 让它生效吗？", "已保存", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                _status.Text = "正在重启 Steam…";
                _ = Task.Run(() =>
                {
            AccountService.ShutdownSteam();
            SteamHardRestart.KillSteam();
            AccountService.StartSteam();
                });
                Notifications.Add("Steam 已重启", "收藏夹应该已经更新。", "ok");
            }
        }
        else
        {
            var advice = ExplainSaveFailure(msg);
            _status.Text = advice;
            MessageBox.Show(msg + Environment.NewLine + Environment.NewLine + "建议：" + advice,
                "未保存", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SaveAndRestart()
    {
        SaveToSteam(silent: true);
        if (!_saved) return;
        _status.Text = "正在重启 Steam…";
        _ = Task.Run(() =>
        {
            AccountService.ShutdownSteam();
            AccountService.StartSteam();
        }).ContinueWith(_ => Dispatcher.BeginInvoke(() =>
        {
            Notifications.Add("收藏已保存", "已重启 Steam。", "ok");
            _status.Text = "已保存并重启 Steam。";
        }));
    }

    private void Reload()
    {
        _file = CollectionsService.Load();
        _selectedId = "";
        RenderCollections();
        _status.Text = $"已从 Steam 读到 {_file.Collections.Count} 个收藏夹。";
        Toast.Show(_status.Text, _file.Collections.Count > 0 ? "ok" : "warn");
    }

    private void CreateCollection()
    {
        var name = Prompt("新建收藏夹", "给新收藏夹起个名字：");
        if (string.IsNullOrWhiteSpace(name)) return;
        CollectionsService.GetOrCreate(_file, name.Trim());
        RenderCollections();
    }

    private void Import()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "JSON|*.json" };
        if (dlg.ShowDialog() != true) return;
        var imported = CollectionsService.Import(dlg.FileName);
        if (imported == null)
        {
            MessageBox.Show("这个文件读不出来。", "导入");
            return;
        }
        _file = imported;
        _selectedId = "";
        RenderCollections();
        MessageBox.Show("已导入到编辑区，点「保存到 Steam」才会生效。", "导入");
    }

    /// <summary>把分类计划展开成「分类 → 具体游戏名」的预览文本。</summary>
    private string BuildPlanText(List<PlanItem> plan, string prefix)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"{prefix} {plan.Count} 个分类，涉及 {plan.Sum(p => p.AppIds.Count)} 个游戏：");
        sb.AppendLine();

        foreach (var item in plan)
        {
            sb.AppendLine($"{item.Name}（{item.AppIds.Count}）");
            var names = item.AppIds.Take(40)
                .Select(id => _games.FirstOrDefault(g => g.AppId == id)?.Name ?? ("AppID " + id));
            sb.AppendLine("    " + string.Join("、", names) + (item.AppIds.Count > 40 ? " …" : ""));
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private void AutoOrganize()
    {
        // 先把标签与商店分类从缓存里读出来（没抓过就是空，预览里会直说）
        var tags = new Dictionary<long, List<string>>();
        var genres = new Dictionary<long, string>();
        var categories = new Dictionary<long, string>();
        foreach (var g in _games)
        {
            var t = StoreService.GetCachedTags(g.AppId);
            if (t.Count > 0) tags[g.AppId] = t.ToList();
            var d = StoreService.GetCached(g.AppId);
            if (d != null && !string.IsNullOrWhiteSpace(d.Genres)) genres[g.AppId] = d.Genres;
            if (d != null && !string.IsNullOrWhiteSpace(d.Categories)) categories[g.AppId] = d.Categories;
        }

        var win = new Window
        {
            Title = "自动整理 · 先看改动再应用",
            Width = 880,
            Height = 840,
            MinWidth = 720,
            MinHeight = 560,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            Background = (Brush)Application.Current.Resources["PanelBg"],
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.CanResize
        };

        var root = new StackPanel { Margin = new Thickness(18) };
        CheckBox mTime = null!, mCat = null!, mGenre = null!, mCombo = null!;
        ComboBox tagLimitCombo = null!;
        ComboBox prefixCombo = null!;
        CheckBox mFeat = null!;
        CheckBox perfect = null!, dropOld = null!;
        TextBox preview = null!;

        string _previewFull = string.Empty;
        int _previewPage = 0;
        const int PreviewLinesPerPage = 30;
        TextBlock _previewPager = null!;
        Button _previewPrev = null!;
        Button _previewNext = null!;

        var hint = Muted(
            "勾几样分类依据，下面就会算出「要建哪些收藏夹、动到几个游戏」。改完点「应用」才落到列表里，" +
            "真正写进 Steam 还要再点「保存到 Steam」。", 0);
        hint.Margin = new Thickness(0, 0, 0, 10);
        root.Children.Add(hint);

        CheckBox Mode(string text, bool on, string tip)
        {
            // 多选：勾几个就按顺序出几批收藏夹（前缀 A/B 或 1/2 由下面那个前缀下拉决定）
            var cb = new CheckBox
            {
                Content = text,
                // 不能用 Chip 样式：它的 TargetType 是 RadioButton，套到 CheckBox 会抛
                // InvalidOperationException —— 之前「打开自动整理就闪退」正是这个
                FontSize = 12.5,
                Foreground = (Brush)Application.Current.Resources["TextSecondary"],
                Cursor = System.Windows.Input.Cursors.Hand,
                IsChecked = on,
                Margin = new Thickness(0, 6, 20, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = tip
            };
            cb.Checked += (_, _) => Refresh();
            cb.Unchecked += (_, _) => Refresh();
            return cb;
        }

        mTime = Mode("按时长", true, "未玩过 / 1 小时内 / 1–10 小时 / 10–50 小时 / 50–200 小时 / 200 小时以上");
        mCat = Mode($"按分类（{categories.Count} 个游戏有分类）", false,
            "商店 Categories：单人 / 多人 / 含成就 / 支持手柄 / 家庭共享…一个游戏可以同时进多个。与「按标签」互斥");
        mGenre = Mode($"按标签（{genres.Count} 个游戏有标签）", false,
            "商店 Genres：动作 / 冒险 / 模拟 / 独立……这是「类型」那一层。与「按分类」互斥");
                mFeat = Mode("按功能（手柄 / 多人 / 云存档…）", false,
                    "只看「能怎么玩」：支持手柄 / 多人合作 / Steam 云 / 家庭共享 / 含成就 / 免费。与其它依据互斥");
        mCombo = Mode("分类 · 标签", false, "如「单人 · 第一人称射击」：第一个分类 + 第一个标签做主夹；选 2/3/全部时，后面的标签再各追加一个「标签 · X」");

        perfect = new CheckBox
        {
            Content = "同时分出「已完美通关」",
            IsChecked = false,
            Margin = new Thickness(0, 8, 20, 0),
            ToolTip = "成就 100% 的单独一个夹，可以和上面任意一种依据同时用（不冲突）"
        };
        perfect.Checked += (_, _) => Refresh();
        perfect.Unchecked += (_, _) => Refresh();

        dropOld = new CheckBox
        {
            Content = "删掉现有的自定义收藏（Steam 自带与智能筛选保留）",
            IsChecked = true,   // 默认勾选：应用时先清掉旧的自定义收藏，否则旧的夹子会一直留着
            Margin = new Thickness(0, 8, 0, 0)
        };

        var modes = new WrapPanel { Orientation = Orientation.Horizontal };
        modes.Children.Add(mTime);
        modes.Children.Add(mCat);
        modes.Children.Add(mGenre);
        modes.Children.Add(mCombo);

        var extras = new WrapPanel { Orientation = Orientation.Horizontal };
        extras.Children.Add(perfect);

        root.Children.Add(modes);
        root.Children.Add(extras);

        // 每个游戏用几个标签参与分组：1 = 只用第一个标签（主收藏夹），2/3 = 后面的标签再各追加一个收藏夹
        tagLimitCombo = new ComboBox
        {
            Width = 300,
            Height = 32,
            VerticalAlignment = VerticalAlignment.Center
        };
        tagLimitCombo.Items.Add("每个游戏只用第 1 个标签");
        tagLimitCombo.Items.Add("前 2 个标签（第 1 个建夹，第 2 个追加）");
        tagLimitCombo.Items.Add("前 3 个标签（第 1 个建夹，第 2/3 个追加）");
        tagLimitCombo.Items.Add("全部标签（不推荐，夹子会很多）");
        tagLimitCombo.SelectedIndex = 1;
        tagLimitCombo.SelectionChanged += (_, _) => { try { Refresh(); } catch { } };

        var limitRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        limitRow.Children.Add(new TextBlock
        {
            Text = "标签数量：",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            Opacity = 0.75
        });
        limitRow.Children.Add(tagLimitCombo);

        // 分类顺序前缀：勾了两种以上依据时，给每批加 A/B 或 1/2，Steam 侧栏就按这个顺序排
        limitRow.Children.Add(new TextBlock
        {
            Text = "　顺序前缀：",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            Opacity = 0.75
        });
        prefixCombo = new ComboBox { Width = 150, Height = 32, VerticalAlignment = VerticalAlignment.Center };
        prefixCombo.Items.Add("不加前缀");
        prefixCombo.Items.Add("字母 A B C…");
        prefixCombo.Items.Add("数字 1 2 3…");
        prefixCombo.SelectedIndex = 1;
        prefixCombo.SelectionChanged += (_, _) => { try { Refresh(); } catch { } };
        limitRow.Children.Add(prefixCombo);

        // 标签合并规则：把多个社区标签看成一个
        var rulesBtn = new Button
        {
            Content = "标签合并规则…",
            Style = (Style)Application.Current.Resources["GhostButton"],
            Height = 30,
            Margin = new Thickness(14, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        rulesBtn.Click += (_, _) =>
        {
            if (TagGroupsDialog.Show(Window.GetWindow(this))) { try { Refresh(); } catch { } }
        };
        limitRow.Children.Add(rulesBtn);
        root.Children.Add(limitRow);
        var collapse = new CheckBox
        {
            Content = "列表里按前缀自动折叠（A · / 1 · 收成一组，点标题展开）",
            IsChecked = App.Settings.Data.AutoCollapsePrefix,
            Margin = new Thickness(0, 8, 0, 0)
        };
        collapse.Checked += (_, _) => { App.Settings.Data.AutoCollapsePrefix = true; App.Settings.Save(); };
        collapse.Unchecked += (_, _) => { App.Settings.Data.AutoCollapsePrefix = false; App.Settings.Save(); };
        root.Children.Add(collapse);
        root.Children.Add(dropOld);

        // 额外要求：只拼进 AI 提示词，不改变返回的 JSON 结构

        var previewLabel = Text("改动预览", 12, true);
        previewLabel.Margin = new Thickness(0, 14, 0, 6);
        root.Children.Add(previewLabel);

        preview = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Height = 230,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            Background = (Brush)Application.Current.Resources["AppBg"],
            Foreground = (Brush)Application.Current.Resources["TextSecondary"]
        };
        root.Children.Add(preview);

        var pagerRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        _previewPrev = new Button { Content = "上一页", Style = (Style)Application.Current.Resources["GhostButton"], Margin = new Thickness(0, 0, 8, 0) };
        _previewNext = new Button { Content = "下一页", Style = (Style)Application.Current.Resources["GhostButton"], Margin = new Thickness(0, 0, 8, 0) };
        _previewPager = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
        _previewPrev.Click += (_, _) => { if (_previewPage > 0) { _previewPage--; ShowPreviewPage(); } };
        _previewNext.Click += (_, _) => { _previewPage++; ShowPreviewPage(); };
        pagerRow.Children.Add(_previewPrev);
        pagerRow.Children.Add(_previewNext);
        pagerRow.Children.Add(_previewPager);
        root.Children.Add(pagerRow);

        void ShowPreviewPage()
        {
            var lines = (_previewFull ?? "").Split(new[] { Environment.NewLine }, StringSplitOptions.None);
            var total = Math.Max(1, lines.Length);
            var pages = Math.Max(1, (total + PreviewLinesPerPage - 1) / PreviewLinesPerPage);
            if (_previewPage >= pages) _previewPage = pages - 1;
            if (_previewPage < 0) _previewPage = 0;
            preview.Text = string.Join(Environment.NewLine, lines.Skip(_previewPage * PreviewLinesPerPage).Take(PreviewLinesPerPage));
            if (_previewPager != null) _previewPager.Text = $"第 {_previewPage + 1}/{pages} 页（共 {total} 行）";
            if (_previewPrev != null) _previewPrev.IsEnabled = _previewPage > 0;
            if (_previewNext != null) _previewNext.IsEnabled = _previewPage < pages - 1;
        }

        // AI 结果的输入框：既能直接粘，也能把文件拖进来
        // (标签已改名为 aiResultLabel，挂在下面 AI 区顶部)

        var input = new TextBox
        {
            AcceptsReturn = true,
            AcceptsTab = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Height = 92,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Background = (Brush)Application.Current.Resources["AppBg"],
            Foreground = (Brush)Application.Current.Resources["TextSecondary"]
        };

        List<PlanItem> plan = new List<PlanItem>();
        var origin = "按上面的依据";

        void Render()
        {
            var existing = _file.Collections.Values.Where(c => !c.IsReadOnly).ToList();
            var names = new HashSet<string>(existing.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);

            var fresh = plan.Where(p => !names.Contains(p.Name)).ToList();
            var merged = plan.Where(p => names.Contains(p.Name)).ToList();
            var gameIds = plan.SelectMany(p => p.AppIds).Distinct().Count();
            var links = plan.Sum(p => p.AppIds.Count);
            var removeCount = dropOld.IsChecked == true ? existing.Count : 0;

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"改动预览 · {origin}");
            sb.AppendLine();
            if (plan.Count == 0)
            {
                sb.AppendLine("  现在勾的依据什么都算不出来 —— 换一个依据试试（标签/分类要先抓过数据）。");
            }
            else
            {
            var tagCount = _games.Count(g => StoreService.GetCachedTags(g.AppId).Count > 0);
            sb.AppendLine($"  参与分类 {categories.Count} 个 · 参与标签 {tagCount} 个");
                sb.AppendLine($"  游戏：涉及 {gameIds} 个不重复的游戏，合计 {links} 条归属（一个游戏可进多个夹）");
                if (removeCount > 0) sb.AppendLine($"  删除：先删掉 {removeCount} 个现有的自定义收藏夹");
                sb.AppendLine();
                foreach (var p in plan)
                {
                    var tag2 = names.Contains(p.Name) ? "并入" : "新建";
                    sb.AppendLine($"  [{tag2}] {p.Name}（{p.AppIds.Count} 个）");
                    var sample = p.AppIds.Take(8)
                        .Select(id => _games.FirstOrDefault(g => g.AppId == id)?.Name ?? ("AppID " + id));
                    sb.Append("        " + string.Join("、", sample));
                    if (p.AppIds.Count > 8) sb.Append(" …");
                    sb.AppendLine();
                }
            }

                // 差异清单：明确写出哪些现有收藏夹会被删、哪些保留
                var planNames = new HashSet<string>(plan.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
                var affected = existing.Where(c => !planNames.Contains(c.Name)).ToList();
                if (dropOld.IsChecked == true && affected.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine($"  将被删除的现有收藏夹（{affected.Count} 个，Steam 自带与智能筛选不在此列）：");
                    foreach (var c in affected.Take(20)) sb.AppendLine($"  [删除] {c.Name}（{c.Added.Count} 个）");
                    if (affected.Count > 20) sb.AppendLine($"  … 还有 {affected.Count - 20} 个");
                }
                else if (dropOld.IsChecked != true && affected.Count > 0)
                {
                    sb.AppendLine($"  另有 {affected.Count} 个现有收藏夹会保留（未勾选「删掉现有的自定义收藏」）。");
                }


        if (categories.Count == 0 && genres.Count == 0) sb.AppendLine("\r\n  注意：商店分类/标签还没抓到，去库里点「抓标签」，抓完这里才有内容。");


            _previewFull = sb.ToString();
            _previewPage = 0;
            ShowPreviewPage();
        }

        void Refresh()
        {
          try
          {
            // 多选：勾中的依据按勾选顺序各出一批收藏夹
            var modes = new List<AutoOrganizer.OrganizeMode>();
            var names = new List<string>();
            if (mCat.IsChecked == true) { modes.Add(AutoOrganizer.OrganizeMode.Category); names.Add("分类"); }
            if (mGenre.IsChecked == true) { modes.Add(AutoOrganizer.OrganizeMode.Genre); names.Add("标签"); }
            if (mCombo.IsChecked == true) { modes.Add(AutoOrganizer.OrganizeMode.CategoryAndGenre); names.Add("分类·标签"); }
            if (mFeat.IsChecked == true) { modes.Add(AutoOrganizer.OrganizeMode.Features); names.Add("功能"); }
            if (mTime.IsChecked == true) { modes.Add(AutoOrganizer.OrganizeMode.Playtime); names.Add("时长"); }
            if (modes.Count == 0) { modes.Add(AutoOrganizer.OrganizeMode.CategoryAndGenre); names.Add("分类·标签"); }

            origin = string.Join(" + ", names);
            if (perfect.IsChecked == true) origin += " + 已完美通关";

            var tagsPerGame = tagLimitCombo.SelectedIndex switch { 0 => 1, 1 => 2, 2 => 3, _ => 0 };
            var prefixStyle = prefixCombo.SelectedIndex switch { 1 => "A", 2 => "1", _ => "" };
            var opt = new AutoOrganizer.OrganizeOptions(
                modes[0], perfect.IsChecked == true, 1, tagsPerGame, modes, prefixStyle);
            plan = AutoOrganizer.Plan(_games, opt, tags, categories, genres, AchievementStore.IsPerfect);
            Render();
          }
          catch (Exception ex)
          {
              App.LogError(ex, "CollectionsPanel.AutoOrganize.Refresh");
              try { preview.Text = "预览出错：" + ex.Message; } catch { }
          }
        }

        dropOld.Checked += (_, _) => Render();
        dropOld.Unchecked += (_, _) => Render();

        bool TryParse(string text, string from)
        {
            var (items, error) = AutoOrganizer.ParseAiJson(text);
            if (items == null)
            {
                MessageBox.Show("解析失败：" + error, "导入分类");
                return false;
            }
            plan = items;
            origin = from;
            Render();
            Toast.Show($"已读入 {plan.Count} 个分类（{plan.Sum(p => p.AppIds.Count)} 条归属），确认无误再点「应用」", "ok", 6000);
            return true;
        }

        void LoadFile(string path)
        {
            try
            {
                var text = System.IO.File.ReadAllText(path);
                input.Text = text;
                TryParse(text, "导入文件 " + System.IO.Path.GetFileName(path));
            }
            catch (Exception ex)
            {
                MessageBox.Show("读取失败：" + ex.Message, "导入分类");
            }
        }

        win.AllowDrop = true;
        win.PreviewDragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        win.Drop += (_, e) =>
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0) return;
            LoadFile(files[0]);
        };

        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };

        Button Btn(string text, string style, Action click)
        {
            var b = new Button
            {
                Content = text,
                Style = (Style)Application.Current.Resources[style],
                Margin = new Thickness(0, 0, 8, 8),
                MinWidth = 0,
                Padding = new Thickness(14, 7, 14, 7)
            };
            b.Click += (_, _) => click();
            return b;
        }

        // 输入框里有能解析的 AI JSON 就当场改用它，并同步预览。
        // askWhenBad：解析不出来时要不要弹窗问「退回勾选计划」——「应用整理」问，
        // 「复制/保存结果」不问（它们只是想拿到当前这份 JSON）。
        bool AdoptInput(bool askWhenBad)
        {
            var raw = (input.Text ?? "").Trim();
            if (raw.Length == 0) return false;

            var (items, error) = AutoOrganizer.ParseAiJson(raw);
            if (items != null)
            {
                plan = items;
                origin = "输入框里的 JSON";
                Render();
                return true;
            }

            if (!askWhenBad) return false;

            var fallback = MessageBox.Show(
                "输入框里的内容没解析出分类：" + error + Environment.NewLine + Environment.NewLine +
                "要继续按上面勾的依据算出来的 " + plan.Count + " 个分类来整理吗？",
                "应用整理", MessageBoxButton.YesNo, MessageBoxImage.Question);
            return fallback == MessageBoxResult.Yes;
        }

        var apply = Btn("应用整理", "PrimaryButton", () =>
        {
            try
            {
                // 2026-11-03 修复：「应用整理」过去只认上面那几个勾算出来的 plan，
                // 输入框里粘好的 AI JSON 一个字都不看。于是「粘 JSON → 直接点应用整理」
                // 等于白点：屏幕上的收藏夹跟刚才一模一样（勾了「删掉现有的自定义收藏」时，
                // 删掉再按老计划原样建回来，看效果就是「点了没反应」）。
                // 现在：输入框里有内容就先按 AI 结果解析并用它；解析不了再问要不要退回勾选计划。
                var rawText = (input.Text ?? "").Trim();
                if (rawText.Length > 0 && !AdoptInput(true)) return;

                if (plan.Count == 0)
                {
                    MessageBox.Show("没有可应用的分类。先勾一种依据，或者把 AI 返回的 JSON 粘到上面的框里。", "应用整理");
                    return;
                }

                var next = new CollectionsFile();
                foreach (var c in _file.Collections.Values)
                {
                    if (dropOld.IsChecked == true && !c.IsReadOnly) continue;
                    next.Collections[c.Id] = c;
                }

                var newNames = 0;
                foreach (var item in plan)
                {
                    var existed = next.Collections.Values.Any(c => !c.IsReadOnly &&
                        string.Equals(c.Name, item.Name, StringComparison.OrdinalIgnoreCase));
                    var target = CollectionsService.GetOrCreate(next, item.Name);
                    foreach (var id in item.AppIds) CollectionsService.AddGame(next, target.Id, id);
                    if (!existed) newNames++;
                }

                // 兜底：算出来的结果一个自定义收藏夹都没有，就别覆盖现有数据（宁可不动）
                if (!next.Collections.Values.Any(c => !c.IsReadOnly))
                {
                    MessageBox.Show("按现在的设置算出来的结果是空的，没有改动任何收藏夹。", "应用整理");
                    return;
                }

                _snapshot = DeepClone(_file);
                _file = next;
                RenderCollections();
                win.Close();

                var msg = $"已按「{origin}」整理：{plan.Count} 个分类 / {plan.Sum(p => p.AppIds.Count)} 条归属" +
                          $"（新建 {newNames} 个、并入 {plan.Count - newNames} 个）。还没写进 Steam —— 点「保存到 Steam」生效";
                App.Note("应用整理：" + origin);
                Toast.Show(msg, "ok", 8000);
            }
            catch (Exception ex)
            {
                // 这里的异常过去会被 App.OnDispatcherException 吞掉（e.Handled = true 后只写日志），
                // 表现就是「点了应用整理什么都没发生」。现在如实弹出来，不再装没看见。
                App.LogError(ex, "CollectionsPanel.ApplyPlan");
                MessageBox.Show("应用整理失败：" + ex.Message, "应用整理");
            }
        });

        var copy = Btn("复制结果到剪贴板", "GhostButton", () =>
        {
            // 输入框里粘着 AI 结果时，复制的必须是它，不是勾选算出来的老计划
            AdoptInput(false);
            if (plan.Count == 0) { MessageBox.Show("还没有可复制的内容。", "复制"); return; }
            var json = PlanJson(plan);
            try
            {
                Clipboard.SetText(json);
                Toast.Show($"已复制 {plan.Count} 个分类的 JSON 到剪贴板", "ok", 4000);
            }
            catch (Exception ex)
            {
                MessageBox.Show("复制失败：" + ex.Message, "复制");
            }
        });

        var save = Btn("保存整理结果", "GhostButton", () =>
        {
            AdoptInput(false);
            if (plan.Count == 0) { MessageBox.Show("还没有可保存的内容。", "保存"); return; }
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                FileName = "steamhelper-分类.json",
                Filter = "JSON|*.json|文本|*.txt",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            };
            if (dlg.ShowDialog() != true) return;
            try
            {
                System.IO.File.WriteAllText(dlg.FileName, PlanJson(plan));
                Toast.Show("已保存到 " + dlg.FileName, "ok", 6000);
            }
            catch (Exception ex)
            {
                MessageBox.Show("保存失败：" + ex.Message, "保存");
            }
        });

        var load = Btn("加载整理结果", "GhostButton", () =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "JSON / 文本|*.json;*.txt|所有文件|*.*" };
            if (dlg.ShowDialog() == true) LoadFile(dlg.FileName);
        });

        var paste = Btn("粘贴整理结果", "GhostButton", () =>
        {
            string text;
            try { text = Clipboard.GetText(); }
            catch (Exception ex) { MessageBox.Show("读剪贴板失败：" + ex.Message, "从剪贴板导入"); return; }
            input.Text = text;
            TryParse(text, "从剪贴板导入");
        });

        var parseInput = Btn("解析上面这段", "GhostButton", () =>
        {
            if (string.IsNullOrWhiteSpace(input.Text)) { MessageBox.Show("输入框是空的。", "解析"); return; }
            TryParse(input.Text, "输入框里的内容");
        });

        // 额外要求：可选输入，只拼进提示词，不改变 AI 返回的 JSON 结构
        var extraReq = new TextBox
        {
            Margin = new Thickness(0, 8, 0, 0),
            Height = 34,
            Style = (Style)Application.Current.Resources["SearchBox"],
            Tag = "例如：按「能不能用手柄」分；把魂类单独一组；每组至少 3 个游戏",
            ToolTip = "可选：写下你对分类的要求，AI 会照做，但返回格式不变"
        };
        // ── 第一块：AI 整理结果输入框 ──
        var aiResultLabel = Text("AI 整理结果（JSON）", 12, true);
        aiResultLabel.Margin = new Thickness(0, 14, 0, 4);
        root.Children.Add(aiResultLabel);
        root.Children.Add(input);

        // 说明文字：过去「粘完直接点应用整理」没人告诉他会白点，踩坑之后加这一行
        var inputHint = Muted("粘好这段 JSON 直接点下面的「应用整理」就会按它建收藏夹（不用先点「解析上面这段」）；输入框空着时才用上面勾的依据。", 0);
        inputHint.Margin = new Thickness(0, 4, 0, 0);
        inputHint.TextWrapping = TextWrapping.Wrap;
        root.Children.Add(inputHint);

        // ── 第一行按钮：应用 / 保存 / 加载 ──
        var aiRow1 = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        aiRow1.Children.Add(apply);
        aiRow1.Children.Add(save);
        aiRow1.Children.Add(load);
        root.Children.Add(aiRow1);

        // ── 附加要求（会拼进提示词）──
        var extraLabel = Muted("AI 整理附加要求（可选，会拼进提示词）", 0);
        extraLabel.Margin = new Thickness(0, 12, 0, 4);
        root.Children.Add(extraLabel);
        root.Children.Add(extraReq);

        var aiClassify = Btn("直接使用 AI 整理", "PrimaryButton", async () =>
        {
            if (!AiClient.IsConfigured)
            {
                MessageBox.Show("先在「设置 → 行为 → AI 整理」里填接口地址与 API Key。", "AI 整理");
                return;
            }

            origin = "AI 分类";
            preview.Text = "正在请 AI 分类，可能要几十秒…";
            var doc = AutoOrganizer.ExportForAi(_games, tags, extraReq.Text);
            var (content, error) = await AiClient.ChatAsync(
                "你是游戏库整理助手。只输出 JSON：{\"categories\":[{\"name\":\"分类名\",\"appids\":[数字]}]}，不要解释。", doc);

            if (!string.IsNullOrEmpty(error))
            {
                preview.Text = "AI 调用失败：" + error;
                return;
            }

            // 不管能不能解析，先把 AI 原文放进输入框 —— 用户要看得见、能改、能再存
            input.Text = content;

            var (items, parseError) = AutoOrganizer.ParseAiJson(content);
            if (items == null)
            {
                preview.Text = "AI 返回无法解析：" + parseError + "\r\n\r\n原文已经放进上面的输入框，可以直接改。";
                return;
            }

            plan = items;
            origin = "AI 分类";
            Render();
            Toast.Show($"AI 分类完成：{plan.Count} 个分类，看预览再点「应用」", "ok", 6000);
        });

        // 内置提示词：一键复制整封提示词，AI 回话再一键粘回来解析
        var copyPrompt = Btn("复制游戏列表+整理提示词", "PrimaryButton", () =>
        {
            try
            {
                var doc = AutoOrganizer.ExportForAi(_games, tags, extraReq.Text);
                Clipboard.SetText(doc);
                Toast.Show($"已复制提示词（{_games.Count} 个游戏），粘给 AI 后把它的回答粘回来即可", "ok", 8000);
            }
            catch (Exception ex) { MessageBox.Show("复制失败：" + ex.Message, "复制提示词"); }
        });

        var pasteAnswer = Btn("粘贴回答并解析", "GhostButton", () =>
        {
            try
            {
                var text = Clipboard.GetText();
                if (string.IsNullOrWhiteSpace(text)) { MessageBox.Show("剪贴板是空的。", "粘贴回答"); return; }
                input.Text = text;
                TryParse(text, "剪贴板里的 AI 回答");
            }
            catch (Exception ex) { MessageBox.Show("读取剪贴板失败：" + ex.Message, "粘贴回答"); }
        });

        // 新增：把整封提示词存成文件，方便发到手机上用别的 AI
        var savePrompt = Btn("保存游戏列表+整理提示词", "GhostButton", () =>
        {
            try
            {
                var doc = AutoOrganizer.ExportForAi(_games, tags, extraReq.Text);
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    FileName = "steamhelper-整理提示词.txt",
                    Filter = "文本|*.txt|所有文件|*.*",
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
                };
                if (dlg.ShowDialog() != true) return;
                System.IO.File.WriteAllText(dlg.FileName, doc, System.Text.Encoding.UTF8);
                Toast.Show($"已保存（{_games.Count} 个游戏）：" + dlg.FileName, "ok", 7000);
            }
            catch (Exception ex) { MessageBox.Show("保存失败：" + ex.Message, "保存提示词"); }
        });


        var openDs = Btn("打开 DeepSeek", "GhostButton", () => Shell.Open("https://chat.deepseek.com"));
        var openDb = Btn("打开豆包", "GhostButton", () => Shell.Open("https://www.doubao.com/chat/"));
        var cancel = Btn("取消", "GhostButton", () => win.Close());


        // ══ AI 整理区（按用户指定顺序）══
        // 第二行：复制 / 保存「游戏列表+整理提示词」，以及直接去两个 AI 网页
        var aiRow2 = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        aiRow2.Children.Add(copyPrompt);
        aiRow2.Children.Add(savePrompt);
        aiRow2.Children.Add(openDs);
        aiRow2.Children.Add(openDb);
        root.Children.Add(aiRow2);

        // 第三行：直接让 AI 整理 / 把回答粘回来 / 解析 / 复制结果 / 取消
        var aiRow3 = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        aiRow3.Children.Add(aiClassify);
        aiRow3.Children.Add(paste);
        aiRow3.Children.Add(parseInput);
        aiRow3.Children.Add(copy);
        aiRow3.Children.Add(cancel);
        root.Children.Add(aiRow3);
        win.Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        Refresh();
        win.ShowDialog();
    }

    /// <summary>把计划导成与导入同构的 JSON（轮子能倒回来）。</summary>
    private static string PlanJson(List<PlanItem> plan)
    {
        var obj = new
        {
            categories = plan.Select(p => new { name = p.Name, appids = p.AppIds }).ToList()
        };
        return System.Text.Json.JsonSerializer.Serialize(obj, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }

    private void Undo()
    {
        if (_snapshot == null)
        {
            MessageBox.Show("这次打开还没有整理过。", "撤销");
            return;
        }
        _file = _snapshot;
        _snapshot = null;
        _selectedId = "";
        RenderCollections();
        MessageBox.Show("已恢复到整理之前（还没写入 Steam）。", "撤销");
    }

    private static string? Prompt(string title, string message)
    {
        var win = new PromptDialog(title, message) { Owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) };
        return win.ShowDialog() == true ? win.Value : null;
    }
}


/// <summary>简单的单行输入对话框（新建/重命名收藏夹用）。</summary>
public class PromptDialog : Window
{
    public string Value { get; set; } = "";

    public PromptDialog(string title, string message)
    {
        Title = title;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = (Brush)Application.Current.Resources["PanelBg"];

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"]
        });

        var box = new TextBox
        {
            Height = 30,
            Margin = new Thickness(0, 10, 0, 0),
            Style = (Style)Application.Current.Resources["SearchBox"]
        };
        root.Children.Add(box);

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };

        var cancel = new Button
        {
            Content = "取消",
            Style = (Style)Application.Current.Resources["GhostButton"],
            MinWidth = 76,
            Margin = new Thickness(0, 0, 8, 0)
        };
        cancel.Click += (_, _) => Close();

        var ok = new Button
        {
            Content = "确定",
            Style = (Style)Application.Current.Resources["PrimaryButton"],
            MinWidth = 76
        };
        ok.Click += (_, _) =>
        {
            Value = box.Text;
            DialogResult = true;
            Close();
        };

        row.Children.Add(cancel);
        row.Children.Add(ok);
        root.Children.Add(row);
        Content = root;

        Loaded += (_, _) => box.Focus();
    }
}