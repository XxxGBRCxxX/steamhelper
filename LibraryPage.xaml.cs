using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SteamHelper;

public partial class LibraryPage : UserControl, IRefreshable
{
    private bool _ownedLoaded;
    private readonly List<GameEntry> _games = new();
    private string _signature = "";
    private List<GameEntry> _allView = new();
    private int _allShown;
    private bool _suppressFilterEvents;   // 批量重置筛选时不重建，最后统一重建一次
    private int _page;
    private bool _autoTagStarted;
    private Dictionary<string, int>? _tagCounts;          // 标签 → 游戏数，抓完标签才算一次
    private bool _suppressFilter;                          // 重建下拉时不要把选中变更当成用户操作
    private readonly ObservableCollection<IdleItem> _idle = new();
    private readonly DispatcherTimer _timer;
    private bool _idleMode;

    private readonly Dictionary<long, Image> _coverTargets = new();

    public LibraryPage()
    {
        InitializeComponent();
        LibraryScroller.ScrollChanged += (_, _) =>
        {
            try
            {
                if (LibraryScroller.ExtentHeight - LibraryScroller.VerticalOffset - LibraryScroller.ViewportHeight > 200) return;
                if (_allShown >= _allView.Count) return;
                AppendCards(60);
            }
            catch { }
        };
        Loaded += (_, _) => { MoveHeaderButtons(); MoveTagButtons(); BuildCategoryCombo(); BuildFilterCombo(); };
        IdleList.ItemsSource = _idle;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => TickIdle();
        _timer.Start();
        ApplyOverrides();
        CoverLoader.CoverLoaded += OnCoverLoaded;
        SortCombo.SelectedIndex = 0;

        if (Environment.GetCommandLineArgs().Contains("--tab=idle", StringComparer.OrdinalIgnoreCase))
            Dispatcher.BeginInvoke(() => TabIdle.IsChecked = true);
    }

    private void OnCoverLoaded(long appId)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnCoverLoaded(appId));
            return;
        }
        if (_coverTargets.TryGetValue(appId, out var img))
            img.Source = CoverLoader.Get(appId);
    }

    /// <summary>切页回来只重排列表；要重新拉接口请点「刷新」。</summary>
    public void Refresh()
    {
        // 切回库页时清掉上一次的搜索/标签/筛选；批量重置期间屏蔽各控件的重建，
        // 否则每改一个控件就整套重建一次（"每点一次库就卡两秒"的主因之一）
        _suppressFilterEvents = true;
        try
        {
            if (SearchBox != null && !string.IsNullOrEmpty(SearchBox.Text)) SearchBox.Text = "";
            if (TagCombo != null && TagCombo.SelectedIndex > 0) TagCombo.SelectedIndex = 0;
            if (FilterAll != null && FilterAll.IsChecked != true) FilterAll.IsChecked = true;
            _page = 0;
        }
        catch { }
        finally { _suppressFilterEvents = false; }

        if (_ownedLoaded)
        {
            if (Signature() == _signature) return;
            Rebuild();
            return;
        }

        _ = ReloadAllAsync();
    }

    public List<GameEntry> AllGames() => _games;

    public void ReloadAll() => _ = ReloadAllAsync();

    /// <summary>在线程池里扫库，界面先显示进度，扫完再一次性建界面（不阻塞 UI 线程）。</summary>
    public async Task ReloadAllAsync()
    {
        try
        {
            if (BusyRing != null) BusyRing.IsActive = true;
            App.Note("读取游戏库");
            CountText.Text = "正在读取游戏库…";
            var games = await Task.Run(() => LibraryService.LoadAll());

            _games.Clear();
            _games.AddRange(games);
            _tagCounts = null;
                ApplyOverrides();
            BuildTagCombo();
            Rebuild();
            RebuildIdle();
            _ = LoadOwnedAsync(force: true);
        }
        catch (Exception ex)
        {
            App.LogError(ex, "LibraryPage.ReloadAllAsync");
            CountText.Text = "读取游戏库失败：" + ex.Message;
        }
    }

    /// <summary>
    /// 读取已购清单。force=false 时如果已经读过就直接返回（切页回来不再重复拉接口/重复渲染）。
    /// </summary>
    private async Task LoadOwnedAsync(bool force = false)
    {
        if (!force && _ownedLoaded) return;

        ShowProgress(force ? "正在同步已购游戏…" : "正在读取已购游戏…");
        try
        {
            await LoadOwnedCoreAsync();
            _ownedLoaded = true;

            // 第一次拿到库之后自动抓一轮标签（不需要用户手动点）
            if (!_autoTagStarted)
            {
                _autoTagStarted = true;
                Dispatcher.BeginInvoke(() => FetchTags_Click(this, new RoutedEventArgs()));
            }
            _ownedLoaded = true;
        }
        finally
        {
            HideProgress();
        }
    }

    private async Task LoadOwnedCoreAsync()
    {
        if (SteamContext.SteamId64 <= 0) return;

        // ① 先走 Web API Key：IPlayerService/GetOwnedGames
        var key = App.Settings.Data.ApiKey;
        if (!string.IsNullOrWhiteSpace(key))
        {
            var url = $"https://api.steampowered.com/IPlayerService/GetOwnedGames/v1/?key={key}" +
                      $"&steamid={SteamContext.SteamId64}&include_appinfo=1&include_played_free_games=1";
            // 必须走反代，直连 api.steampowered.com 在墙内会返回 null
            var json = await Http.ProxyGetAsync(url, App.Settings.Data.Cookie ?? "", TimeSpan.FromSeconds(15));

            if (!string.IsNullOrWhiteSpace(json))
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("response", out var r) &&
                        r.TryGetProperty("games", out var games) && games.ValueKind == System.Text.Json.JsonValueKind.Array)
                    {
                        var owned = new List<(long, string, int)>();
                        foreach (var g in games.EnumerateArray())
                        {
                            var id = g.TryGetProperty("appid", out var a) ? a.GetInt64() : 0;
                            if (id <= 0) continue;
                            var name = g.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                            var minutes = g.TryGetProperty("playtime_forever", out var p) ? p.GetInt32() : 0;
                            owned.Add((id, name, minutes));
                        }

                        if (owned.Count > 0)
                        {
                            ApplyOwned(owned);
                            return;
                        }
                    }
                }
                catch
                {
                    // 落到 Cookie
                }
            }
        }

        // ② Key 不可用时退回 Cookie：社区「我的游戏」页一次拉全量
        if (Session.HasCookie)
        {
            var games = await Session.GetGamesListAsync();
            if (games.Count > 0)
            {
                ApplyOwned(games.Select(g => (g.appId, g.name, g.minutes)).ToList());
                return;
            }
        }

        // ③ 都没有：保持本机 manifest 的结果
    }

    private void ApplyOwned(List<(long appId, string name, int minutes)> owned)
    {
        // 让估值 / 统计 / 我的页也能看到「全部已购」
        LibraryService.RememberOwned(owned);
        var map = owned.ToDictionary(o => o.appId, o => (o.name, o.minutes));

        foreach (var g in _games.Where(g => g.Installed).ToList())
        {
            if (map.TryGetValue(g.AppId, out var info))
            {
                if (g.PlaytimeMinutes == 0) g.PlaytimeMinutes = info.minutes;
            }
            else g.IsFamily = true;
        }

        var added = 0;
        foreach (var (id, name, minutes) in owned)
        {
            if (_games.Any(g => g.AppId == id)) continue;
            _games.Add(new GameEntry
            {
                AppId = id,
                Name = string.IsNullOrWhiteSpace(name) ? "AppID " + id : name,
                Installed = false,
                PlaytimeMinutes = minutes
            });
            added++;
        }

        if (added > 0) ApplyOverrides();
        BuildTagCombo();
        Rebuild();
    }

    private void ApplyOverrides()
    {
        var renamed = App.Settings.Data.Renamed;
        var covers = App.Settings.Data.Covers;
        foreach (var g in _games)
        {
            if (renamed.TryGetValue(g.AppId.ToString(), out var n) && !string.IsNullOrWhiteSpace(n))
                g.Name = n;
            if (covers.TryGetValue(g.AppId.ToString(), out var c) && !string.IsNullOrWhiteSpace(c))
                g.CoverPathOverride = c;
        }
    }

    private Border? _progressHost;
    private ProgressBar? _progressBar;
    private TextBlock? _progressText;

    /// <summary>库页底部的圆角进度条（主题色），加载/同步时显示，完成后隐藏。</summary>
    private void EnsureProgress()
    {
        try
        {
            if (_progressHost != null || Content is not Grid root) return;

            _progressBar = new ProgressBar
            {
                Height = 6,
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                Background = (Brush)FindResource("HoverBg"),
                Foreground = (Brush)FindResource("AccentBrush"),
                BorderThickness = new Thickness(0)
            };
            _progressText = new TextBlock
            {
                FontSize = 10.5,
                Margin = new Thickness(0, 4, 0, 0),
                Foreground = (Brush)FindResource("TextSecondary")
            };

            var inner = new StackPanel();
            inner.Children.Add(_progressBar);
            inner.Children.Add(_progressText);

            _progressHost = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = (Brush)FindResource("CardBg"),
                BorderBrush = (Brush)FindResource("BorderSoft"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 6),
                VerticalAlignment = VerticalAlignment.Bottom,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                Child = inner,
                Tag = "progress"
            };
            Grid.SetRow(_progressHost, 2);
            root.Children.Add(_progressHost);
        }
        catch (Exception ex)
        {
            App.LogError(ex, "LibraryPage.EnsureProgress");
        }
    }

    private void ShowProgress(string text, double percent = 0, bool indeterminate = true)
    {
        EnsureProgress();
        if (_progressHost == null) return;
        _progressHost.Visibility = Visibility.Visible;
        if (_progressText != null) _progressText.Text = text;
        if (_progressBar != null)
        {
            _progressBar.IsIndeterminate = indeterminate;
            if (!indeterminate) _progressBar.Value = percent;
        }
    }

    private void HideProgress()
    {
        if (_progressHost != null) _progressHost.Visibility = Visibility.Collapsed;
    }

    /// <summary>筛选状态指纹（搜索词 / 分类 / 标签 / 筛选 / 页数 / 数量），用来判断要不要重建列表。</summary>
    private string Signature()
        => string.Join("|",
            SearchBox?.Text ?? "",
            _categoryCombo?.SelectedIndex ?? -1,
            TagCombo?.SelectedIndex ?? -1,
            FilterAll?.IsChecked == true,
            _page,
            _games.Count,
            _tagCounts?.Count ?? -1);

    /// <summary>「已安装」判定：appmanifest 标记优先，其次看安装目录是否真的存在（防路径解析失败）。</summary>
    private static bool IsInstalled(GameEntry g)
    {
        if (g.Installed) return true;
        try { return !string.IsNullOrWhiteSpace(g.Path) && System.IO.Directory.Exists(g.Path); }
        catch { return false; }
    }

    private void Rebuild()
    {
        GamePanel.Children.Clear();
        _coverTargets.Clear();
        var query = SearchBox.Text?.Trim() ?? "";
        // 本次渲染只取一次标签，后面的分类/标签过滤都读这份快照
        var tagSnap = new Dictionary<long, IReadOnlyList<string>>(_games.Count);
        foreach (var g in _games) tagSnap[g.AppId] = StoreService.GetCachedTags(g.AppId);
        IReadOnlyList<string> TagsOf(long id) => tagSnap.TryGetValue(id, out var v) ? v : Array.Empty<string>();

        // 被「隐藏此游戏」标记过的不再出现在库里（过去只写设置、没人读，按钮等于无效）
        var hidden = App.Settings.Data.HiddenApps;
        IEnumerable<GameEntry> list = hidden.Count == 0
            ? _games
            : _games.Where(g => !hidden.Contains(g.AppId));
        if (!string.IsNullOrEmpty(query))
            list = list.Where(g => g.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                   g.AppId.ToString().Contains(query));

        // ① 分类（第一级）
        var category = (_categoryCombo?.SelectedItem as string) ?? "全部分类";
        if (category != "全部分类") list = list.Where(g => MatchCategory(g, category, TagsOf));

        // ② 标签（第二级）：没命中就是空列表。
        //    过去 0 命中时退回「不筛」，用户选一个冷门标签会看到全部 400 个游戏，以为筛选坏了。
        var tagSel = (TagCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        if (!string.IsNullOrEmpty(tagSel))
        {
            list = list.Where(g => TagsOf(g.AppId).Any(t => t.Contains(tagSel, StringComparison.OrdinalIgnoreCase)));
        }
        list = FilterInstalled.IsChecked == true ? list.Where(g => g.Installed)
             : FilterNotInstalled.IsChecked == true ? list.Where(g => !g.Installed)
             : FilterPerfect.IsChecked == true ? list.Where(g => AchievementStore.IsPerfect(g.AppId))
             : FilterFamily.IsChecked == true ? list.Where(g => g.IsFamily)
             : FilterIdle.IsChecked == true ? list.Where(g => _idle.Any(i => i.AppId == g.AppId))
             : list;

        list = SortCombo.SelectedIndex switch        {
            1 => list.OrderByDescending(g => g.PlaytimeMinutes),
            2 => list.OrderByDescending(g => g.AddedAt),
            3 => list.OrderBy(g => g.Name, StringComparer.CurrentCulture),
            4 => list.OrderByDescending(g => g.SizeOnDisk),
            5 => list.OrderByDescending(g => g.ReleaseSort),
            _ => list.OrderByDescending(g => g.LastPlayedUnix)
        };

        // 分页：0 = 不分页；否则每页 App.Settings.Data.LibraryPageSize 个
        var all = list.ToList();
        var pageSize = App.Settings.Data.LibraryPageSize;

        if (pageSize <= 0)
        {
            EmptyHint.Visibility = all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            RenderPager(1, all.Count);

            // 按需虚拟化：先画 60 张，滚到底再追加 60 张（401 张全建会卡死）
            _allView = all;
            _allShown = 0;
            AppendCards(60);
            CountText.Text = $"已显示 {_allShown} / 共 {_allView.Count}（向下滚动继续）";
            _signature = Signature();
            return;
        }

        var pages = Math.Max(1, (all.Count + pageSize - 1) / pageSize);
        if (_page >= pages) _page = pages - 1;
        if (_page < 0) _page = 0;

        var items = all.Skip(_page * pageSize).Take(pageSize).ToList();
        // 分页模式也按需建卡：一页可能设成 500，一次建完照样卡
        _allView = all.Skip(_page * pageSize).Take(pageSize).ToList();
        _allShown = 0;
        AppendCards(Math.Min(60, _allView.Count));

        RenderPager(pages, all.Count);
        EmptyHint.Visibility = GamePanel.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = $"显示 {GamePanel.Children.Count} / 共 {_games.Count}";
        _signature = Signature();
        var hasKey = !string.IsNullOrWhiteSpace(App.Settings.Data.ApiKey);
        // 已经拿到全部已购（Cookie 或 API Key 任意一条路成功）就不必再提示
            KeyHint.Visibility = hasKey || _ownedLoaded || _games.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string BuildSub(GameEntry g)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(g.PlaytimeText)) parts.Add(g.PlaytimeText);
        if (g.Installed && !string.IsNullOrWhiteSpace(g.SizeText)) parts.Add(g.SizeText);

        var ach = AchievementStore.Get(g.AppId);
        if (ach.HasValue && ach.Value.total > 0)
            parts.Add(ach.Value.unlocked >= ach.Value.total
                ? $"完美通关 {ach.Value.total}/{ach.Value.total}"
                : $"成就 {ach.Value.unlocked}/{ach.Value.total}");

        return string.Join(" · ", parts);
    }

    private void RenderPager(int pages, int total)
    {
        try
        {
            if (Content is not Grid root) return;

            var existing = root.Children.OfType<Border>().FirstOrDefault(sp => (sp.Tag as string) == "pager");
            if (existing != null) root.Children.Remove(existing);
            if (pages <= 1) return;

            var pager = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = (Brush)FindResource("CardBg"),
                BorderBrush = (Brush)FindResource("BorderSoft"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 4, 10, 4),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 12, 0, 8),
                Tag = "pager"
            };
            Grid.SetRow(pager, 2);

            var pagerRow = new StackPanel { Orientation = Orientation.Horizontal };
            var prev = new Button
            {
                Content = "上一页",
                Style = (Style)FindResource("GhostButton"),
                IsEnabled = _page > 0,
                Margin = new Thickness(0, 0, 8, 0)
            };
            prev.Click += (_, _) => { _page--; Rebuild(); };

            var info = new TextBlock
            {
                Text = $"第 {_page + 1} / {pages} 页 · 共 {total} 个",
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                Foreground = (Brush)FindResource("TextSecondary")
            };

            var next = new Button
            {
                Content = "下一页",
                Style = (Style)FindResource("GhostButton"),
                IsEnabled = _page < pages - 1
            };
            next.Click += (_, _) => { _page++; Rebuild(); };

            pagerRow.Children.Add(prev);
            pagerRow.Children.Add(info);
            pagerRow.Children.Add(next);
            pager.Child = pagerRow;
            root.Children.Add(pager);
        }
        catch (Exception ex)
        {
            App.LogError(ex, "LibraryPage.RenderPager");
        }
    }


    /// <summary>后台解码封面，好了再贴到控件上；页面已卸载就直接丢掉。</summary>
    private async Task FillCoverAsync(long appId, Image image)
    {
        try
        {
            var src = await CoverLoader.LoadAsync(appId);
            if (src == null || !IsLoaded) return;
            await Dispatcher.InvokeAsync(() => { if (IsLoaded) image.Source = src; });
        }
        catch { }
    }

    /// <summary>追加最多 n 张卡片（滚到底时按需再调）。</summary>
    private void AppendCards(int n)
    {
        try
        {
            var end = Math.Min(_allView.Count, _allShown + n);
            for (var i = _allShown; i < end; i++)
            {
                if (!IsLoaded) return;
                GamePanel.Children.Add(BuildCard(_allView[i]));
            }
            _allShown = end;
            CountText.Text = _allShown >= _allView.Count
                ? $"显示 {_allShown} / 共 {_games.Count}"
                : $"已显示 {_allShown} / 共 {_allView.Count}（向下滚动继续）";
        }
        catch (Exception ex) { App.LogError(ex, "LibraryPage.AppendCards"); }
    }

    private Border BuildCard(GameEntry g)
    {
        var card = new Border
        {
            Style = (Style)FindResource("Card"),
            Width = 168,
            Margin = new Thickness(5),
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(12),
            Cursor = Cursors.Hand,
            Tag = g
        };

        // 只取内存缓存；没命中就留占位，后台解码完再补（避免一进库页解 50 张图卡住）
        var image = new Image { Stretch = Stretch.UniformToFill, Height = 214 };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        if (CoverLoader.TryGetCached(g.AppId, out var cachedCover) && cachedCover != null)
            image.Source = cachedCover;
        else
            _ = FillCoverAsync(g.AppId, image);
        _coverTargets[g.AppId] = image;

        var cover = new Border
        {
            CornerRadius = new CornerRadius(11, 11, 0, 0),
            ClipToBounds = true,
            Height = 214,
            Background = (Brush)FindResource("HoverBg"),
            Child = image
        };

        // 右上角安装状态角标：已安装（绿）/ 未安装（灰）
        var stateBadge = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = g.Installed
                ? new SolidColorBrush(Color.FromArgb(225, 0x2C, 0x7A, 0x4E))
                : new SolidColorBrush(Color.FromArgb(205, 0x3A, 0x40, 0x4C)),
            Padding = new Thickness(6, 2, 6, 2),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 8, 0),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = IsInstalled(g) ? "已安装" : "未安装",
                FontSize = 10,
                Foreground = Brushes.White
            }
        };

        var coverGrid = new Grid();
        coverGrid.Children.Add(cover);
        coverGrid.Children.Add(stateBadge);
        var name = new TextBlock
        {
            Text = g.Name,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimary"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(10, 8, 10, 0)
        };
        var sub = new TextBlock
        {
            Text = BuildSub(g),
            FontSize = 10.5,
            Foreground = (Brush)FindResource("TextSecondary"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(10, 3, 10, 9)
        };

        var panel = new StackPanel();
        panel.Children.Add(coverGrid);
        panel.Children.Add(name);
        panel.Children.Add(sub);
        card.Child = panel;

        card.MouseLeftButtonUp += (_, _) => OpenLaunchDialog(g);
        card.MouseEnter += (_, _) => card.Background = (Brush)FindResource("HoverBg");
        card.MouseLeave += (_, _) => card.Background = (Brush)FindResource("CardBg");
        card.ContextMenu = BuildMenu(g);
        // 默认的右键弹菜单在某些容器里会被吃掉，这里显式打开
        card.MouseRightButtonUp += (_, e) =>
        {
            var cm = card.ContextMenu;
            if (cm == null) return;
            cm.PlacementTarget = card;
            cm.IsOpen = true;
            e.Handled = true;
        };
        return card;
    }

    private ContextMenu BuildMenu(GameEntry g)
    {
        var menu = new ContextMenu();
            // 第一项由下面按「已安装 / 未安装」二选一，这里不再重复添加
        // 未安装的游戏：菜单里的第一项改成「在 Steam 里安装」
        menu.Items.Add(g.Installed
            ? Item("通过 Steam 启动", "\uE768", () => GameLaunch.WithCloudCheck(g.AppId, g.Name))
            : Item("在 Steam 里安装", "\uE896", () => Shell.Open($"steam://install/{g.AppId}")));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("打开文件所在位置", "\uE838", () => SteamContext.OpenFolder(g.Path)));
        menu.Items.Add(Item("查看游戏详情", "\uE946", () => new DetailsWindow(g) { Owner = Window.GetWindow(this) }.ShowDialog()));
            menu.Items.Add(Item("复制游戏名", "\uE8C8", () => { try { Clipboard.SetText(g.Name); Toast.Show("已复制：" + g.Name, "ok", 3000); } catch (Exception ex) { Toast.Show("复制失败：" + ex.Message, "error", 4000); } }));
        menu.Items.Add(Item("生成分享图", "\uE8B9", () => new ShareWindow(g) { Owner = Window.GetWindow(this) }.ShowDialog()));
        menu.Items.Add(Item("重命名 / 换封面", "\uE70F", () => new EditGameWindow(g) { Owner = Window.GetWindow(this) }.ShowDialog()));
        menu.Items.Add(Item("修改成就…", "\uE7C1", () => new AchievementDialog(g) { Owner = Window.GetWindow(this) }.ShowDialog()));
        menu.Items.Add(new Separator());


        var stateItem = new MenuItem { Header = "标记状态", Icon = "\uE8EC" };
        foreach (var s in GameStates.All)
        {
            var key = s.Key; var label = s.Label;
            var mi = new MenuItem { Header = (GameStates.Get(g.AppId) == key ? "✓ " : "") + label };
            mi.Click += (_, _) =>
            {
                GameStates.Set(g.AppId, GameStates.Get(g.AppId) == key ? null : key);
                Rebuild();
                Toast.Show(GameStates.Get(g.AppId) == null ? "已清除状态" : "已标记为「" + label + "」", "ok", 3000);
            };
            stateItem.Items.Add(mi);
        }
        menu.Items.Add(stateItem);

        var favItem = new MenuItem { Header = "添加到收藏", Icon = "\uE734" };
        var collections = CollectionsService.Load();
        foreach (var c in collections.Collections.Values)
        {
                var inIt = c.Added.Contains(g.AppId);
                var mi = new MenuItem
                {
                    Header = (inIt ? "✓ " : "") + c.Name + (c.IsReadOnly ? "（只读）" : ""),
                    Icon = "\uE8EC",
                    IsEnabled = !c.IsReadOnly
                };
            mi.Click += (_, _) =>
            {
                var (ok, msg) = CollectionsService.AddGame(c.Id, g.AppId);
                MessageBox.Show(ok ? $"已加入收藏「{c.Name}」。" : "没能写进 Steam：" + msg,
                    "收藏", MessageBoxButton.OK,
                    ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
            };
            favItem.Items.Add(mi);
        }
            if (favItem.Items.Count == 0)
            {
                favItem.Items.Add(new MenuItem { Header = "还没有收藏夹", IsEnabled = false });
            }
            favItem.Items.Add(new Separator());
            var mkNew = new MenuItem { Header = "新建收藏夹并加入…", Icon = "\uE710" };
            mkNew.Click += (_, _) =>
            {
                var dlg = new PromptDialog("新建收藏夹", "给新收藏夹起个名字：") { Owner = Window.GetWindow(this) };
                if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.Value)) return;
                var file = CollectionsService.Load();
                var c2 = CollectionsService.GetOrCreate(file, dlg.Value.Trim());
                CollectionsService.AddGame(file, c2.Id, g.AppId);
                // 保存会因「Steam 正在运行 / 权限不足」失败：必须如实告诉用户，
                // 过去忽略返回值，界面说「已加入」，其实一个字节都没写进 Steam。
                var (ok, msg) = CollectionsService.Save(file);
                MessageBox.Show(ok ? $"已新建「{c2.Name}」并加入。" : "没能写进 Steam：" + msg,
                    "收藏", MessageBoxButton.OK,
                    ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
            };
            favItem.Items.Add(mkNew);
        menu.Items.Add(favItem);
        menu.Items.Add(new Separator());

        menu.Items.Add(Item("隐藏此游戏", "\uE7B3", () =>
        {
            if (!App.Settings.Data.HiddenApps.Contains(g.AppId))
                App.Settings.Data.HiddenApps.Add(g.AppId);   // 判重：反复点不会把设置文件撑大
            App.Settings.Save();
            Rebuild();   // Rebuild 会按 HiddenApps 过滤，不用动 _games（下次刷新还在）
            Notifications.Add("已隐藏游戏", g.Name + " 不再出现在库里（可在设置里恢复）。", "info");
        }));
        menu.Items.Add(Item("清空创意工坊内容", "\uE74D", () => ClearWorkshop(g)));
        menu.Items.Add(Item("清空本地存档与配置", "\uE74D", () => ClearLocalData(g)));
        menu.Items.Add(Item("卸载游戏", "\uE74D", () =>
        {
            if (MessageBox.Show($"确定要卸载 {g.Name}？\n会打开 Steam 的卸载确认框。", "卸载",
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK)
                Shell.Open($"steam://uninstall/{g.AppId}");
        }));
        return menu;
    }

    private static MenuItem Item(string header, string icon, Action action)
    {
        var mi = new MenuItem { Header = header, Icon = icon };
        mi.Click += (_, _) => action();
        return mi;
    }

    private void DirectLaunch(GameEntry g)
    {
        var exe = LibraryService.FindExecutable(g);
        if (exe == null)
        {
            MessageBox.Show("没找到可执行文件，可能这个游戏必须由 Steam 启动。", "直接启动",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo { FileName = exe, WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show("启动失败：" + ex.Message, "直接启动", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenLaunchDialog(GameEntry g)
    {
        // 没安装的游戏不该弹「启动」：直接去 Steam 的安装页
        if (!g.Installed)
        {
            try
            {
                Shell.Open($"steam://install/{g.AppId}");
                Toast.Show($"已在 Steam 里打开「{g.Name}」的安装页", "ok", 4000);
            }
            catch (Exception ex)
            {
                Toast.Show("打开安装页失败：" + ex.Message, "error");
            }
            return;
        }

        var win = new LaunchWindow(g) { Owner = Window.GetWindow(this) };
        win.ShowDialog();
    }

    private void ClearWorkshop(GameEntry g)
    {
        var dir = Path.Combine(g.LibraryRoot, "steamapps", "workshop", "content", g.AppId.ToString());
        if (!Directory.Exists(dir))
        {
            MessageBox.Show("这个游戏没有本地创意工坊内容。", "清空 Mods", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (MessageBox.Show($"将删除：\n{dir}\n\n删掉后订阅的 Mod 需要重新在 Steam 里下载。继续？", "清空创意工坊",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK)
        {
            try { Directory.Delete(dir, true); MessageBox.Show("已清空。", "清空创意工坊"); }
            catch (Exception ex) { MessageBox.Show("删除失败：" + ex.Message, "清空创意工坊", MessageBoxButton.OK, MessageBoxImage.Error); }
        }
    }

    private void ClearLocalData(GameEntry g)
    {
        var dir = Path.Combine(SteamContext.UserDataPath, g.AppId.ToString());
        if (!Directory.Exists(dir))
        {
            MessageBox.Show("这个账号下没有该游戏的本地数据目录。", "清空本地数据", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (MessageBox.Show($"将删除：\n{dir}\n\n包括本地存档、按键设置等（云存档不受影响）。继续？", "清空本地数据",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK)
        {
            try { Directory.Delete(dir, true); MessageBox.Show("已清空。", "清空本地数据"); }
            catch (Exception ex) { MessageBox.Show("删除失败：" + ex.Message, "清空本地数据", MessageBoxButton.OK, MessageBoxImage.Error); }
        }
    }

    // ───────── 挂时长 ─────────
    private void AddIdle(GameEntry g)
    {
        if (_idle.Any(i => i.AppId == g.AppId)) return;
        var entry = App.Settings.Data.IdleGames.FirstOrDefault(x => x.AppId == g.AppId);
        if (entry == null)
        {
            entry = new IdleEntry { AppId = g.AppId, Name = g.Name, Mode = "Always" };
            App.Settings.Data.IdleGames.Add(entry);
            App.Settings.Save();
        }
        RebuildIdle();
        Rebuild();
    }

    private void RebuildIdle()
    {
        // 不能整表清空重建：IdleItem 里存着「是否正在挂、从什么时候开始」，
        // 重建一次就会让正在挂时长的条目变成「已暂停」、本次挂机时长归零。
        // 这里只做增删与展示字段更新，运行状态原样保留。
        var wanted = App.Settings.Data.IdleGames.Select(e => e.AppId).ToHashSet();

        for (var i = _idle.Count - 1; i >= 0; i--)
            if (!wanted.Contains(_idle[i].AppId)) _idle.RemoveAt(i);

        foreach (var item in _idle)
        {
            var game = _games.FirstOrDefault(g => g.AppId == item.AppId);
            item.UpdateGame(game?.Cover, game?.Path ?? "");
        }

        foreach (var e in App.Settings.Data.IdleGames)
        {
            if (_idle.Any(i => i.AppId == e.AppId)) continue;
            var game = _games.FirstOrDefault(g => g.AppId == e.AppId);
            _idle.Add(new IdleItem(e, game?.Cover, e.Name, game?.Path ?? ""));
        }

        IdleEmpty.Visibility = _idle.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TickIdle()
    {
        if (!_idleMode) return;
        foreach (var item in _idle)
        {
            if (!item.Running) continue;
            item.Refresh();
            if (item.ShouldStop)
            {
                IdleService.Stop(item.AppId, item.GamePath);
                item.MarkStopped();
            }
        }
    }

    private void IdleToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not IdleItem item) return;
        if (item.Running)
        {
            IdleService.Stop(item.AppId, item.GamePath);
            item.MarkStopped();
        }
        else
        {
            IdleService.Start(item.AppId);
            item.MarkStarted();
        }
        App.Settings.Save();
    }

    private void IdleRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not IdleItem item) return;
        if (item.Running) IdleService.Stop(item.AppId, item.GamePath);
        App.Settings.Data.IdleGames.RemoveAll(x => x.AppId == item.AppId);
        App.Settings.Save();
        RebuildIdle();
        Rebuild();
    }

    // ───────── 工具栏 ─────────
    private void SubTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _idleMode = TabIdle.IsChecked == true;
        LibraryScroller.Visibility = _idleMode ? Visibility.Collapsed : Visibility.Visible;
        IdleView.Visibility = _idleMode ? Visibility.Visible : Visibility.Collapsed;
        Toolbar.Visibility = _idleMode ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Filter_Changed(object sender, RoutedEventArgs e) { if (IsLoaded) Rebuild(); }
    private void Sort_Changed(object sender, SelectionChangedEventArgs e) { if (IsLoaded && !_suppressFilterEvents) Rebuild(); }
    private void Search_Changed(object sender, TextChangedEventArgs e) { if (IsLoaded && !_suppressFilterEvents) Rebuild(); }
    private void Tag_Changed(object sender, SelectionChangedEventArgs e) { if (IsLoaded && !_suppressFilterEvents) Rebuild(); }

    /// <summary>从已缓存标签里汇总前 40 个，填进筛选下拉。</summary>
    /// <summary>分类是唯一的第一级筛选（单人/多人/VR/手柄/成就），标签是第二级。</summary>
    private static readonly (string Name, string[] Keys)[] Categories =
    {
        ("单人", new[] { "单人" }),
        ("多人", new[] { "多人", "在线合作", "局域网" }),
        ("VR", new[] { "VR" }),
        ("支持手柄", new[] { "控制器", "手柄" }),
        ("包含成就", new[] { "成就" }),
    };

    private static bool MatchCategory(GameEntry g, string category, Func<long, IReadOnlyList<string>> tagsOf)
    {
        var rule = Categories.FirstOrDefault(c => c.Name == category);
        if (rule.Keys == null) return true;
        var tags = tagsOf(g.AppId);
        return rule.Keys.Any(k => tags.Any(t => t.Contains(k, StringComparison.OrdinalIgnoreCase)));
    }
    /// <summary>功能类词：属于「分类」那一侧，标签里不该再出现。</summary>
    private static readonly string[] FeatureWords =
    {
        "单人", "多人", "在线合作", "局域网", "VR", "控制器", "手柄",
        "成就", "家庭共享", "Steam 云", "云存档", "远程同乐", "创意工坊", "跨平台", "分屏"
    };

    /// <summary>分类词/功能词都不再出现在标签里（右侧只留动作、独立、冒险这类类型标签）。</summary>
    private static bool IsCategoryWord(string tag)
        => Categories.Any(c => c.Keys != null && c.Keys.Any(k => tag.Contains(k, StringComparison.OrdinalIgnoreCase)))
           || FeatureWords.Any(k => tag.Contains(k, StringComparison.OrdinalIgnoreCase));

    private void BuildTagCombo()
    {
        var selected = (TagCombo.SelectedItem as ComboBoxItem)?.Tag as string;

        if (_tagCounts == null)
        {
            var c2 = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in _games)
                foreach (var tg in StoreService.GetCachedTags(g.AppId))
                    c2[tg] = c2.TryGetValue(tg, out var n) ? n + 1 : 1;
            _tagCounts = c2;
        }
        var counts = _tagCounts;

        // 标签下拉只留「社区标签」（第一人称射击 / 立体声 / 色情内容 这类），
        // 把类型词（动作/独立/冒险…）也排除掉，避免 Genre 淹没真正的标签
        string[] genreWords = { "动作", "冒险", "独立", "模拟", "角色扮演", "策略", "休闲", "竞速",
                                "体育", "免费", "大型多人在线", "抢先体验", "早期访问" };
        var top = counts.Where(kv => !IsCategoryWord(kv.Key)
                && !genreWords.Any(gw => kv.Key.Contains(gw, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Take(400).ToList();

        TagCombo.Items.Clear();
        TagCombo.Items.Add(new ComboBoxItem { Content = $"标签（{counts.Count}）", Tag = null });
        foreach (var kv in top)
            TagCombo.Items.Add(new ComboBoxItem { Content = $"{kv.Key}（{kv.Value}）", Tag = kv.Key });

        var index = 0;
        if (!string.IsNullOrEmpty(selected))
            for (var i = 0; i < TagCombo.Items.Count; i++)
                if (TagCombo.Items[i] is ComboBoxItem it && (it.Tag as string) == selected) { index = i; break; }
        TagCombo.SelectedIndex = index;
    }

    /// <summary>分类下拉：插到标签下拉前面，做成一级筛选。</summary>
    private ComboBox? _categoryCombo;

    /// <summary>把「已安装/未安装/完美通关/来自家庭」五个胶囊收进一个下拉，工具栏不再拥挤。</summary>
    private ComboBox? _filterCombo;

    private void BuildFilterCombo()
    {
        try
        {
            if (_filterCombo != null) return;
            if (FilterAll?.Parent is not Panel chipHost) return;

            _filterCombo = new ComboBox
            {
                Width = 116,
                Height = 34,
                Margin = new Thickness(0, 0, 8, 0),
                FontSize = 12.5,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            foreach (var s in new[] { "全部", "已安装", "未安装", "完美通关", "来自 Steam 家庭" })
                _filterCombo.Items.Add(s);
            _filterCombo.SelectedIndex = 0;
            _filterCombo.SelectionChanged += (_, _) =>
            {
                if (_suppressFilter) return;
                var i = _filterCombo.SelectedIndex;
                var target = i switch { 1 => FilterInstalled, 2 => FilterNotInstalled, 3 => FilterPerfect, 4 => FilterFamily, _ => FilterAll };
                if (target != null) target.IsChecked = true;
                _page = 0;
                Rebuild();
            };

            // 原胶囊隐藏，只留下拉
            foreach (var chip in new[] { FilterAll, FilterInstalled, FilterNotInstalled, FilterPerfect, FilterFamily })
                if (chip != null) chip.Visibility = Visibility.Collapsed;

            // 放进原来的胶囊容器（胶囊已隐藏），位置就在标签下拉之后，不会压住搜索框
            chipHost.Children.Insert(0, _filterCombo);
        }
        catch (Exception ex)
        {
            App.LogError(ex, "LibraryPage.BuildFilterCombo");
        }
    }
    private void BuildCategoryCombo()
    {
        try
        {
            if (_categoryCombo != null || TagCombo?.Parent is not Panel host) return;

            _categoryCombo = new ComboBox
            {
                Width = 132,
                Height = 34,
                Margin = new Thickness(0, 0, 8, 0),
                FontSize = 12.5, VerticalContentAlignment = VerticalAlignment.Center
            };
            _categoryCombo.Items.Add("全部分类");
            foreach (var c in Categories) _categoryCombo.Items.Add(c.Name);
            _categoryCombo.SelectedIndex = 0;
            _categoryCombo.SelectionChanged += (_, _) => { if (_suppressFilterEvents) return; _page = 0; Rebuild(); };

            var idx = host.Children.IndexOf(TagCombo);
            host.Children.Insert(Math.Max(0, idx), _categoryCombo);
        }
        catch (Exception ex)
        {
            App.LogError(ex, "LibraryPage.BuildCategoryCombo");
        }
    }


    private async void FetchAchievements_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(App.Settings.Data.ApiKey))
        {
            Toast.Show("先在「设置 → Steam」里填 Web API Key，成就接口只认它。", "warn", 6000);
            return;
        }

        var ids = _games.Select(g => g.AppId).Distinct().ToList();
        if (ids.Count == 0) return;

        AchievementFetchButton.IsEnabled = false;
        try
        {
            var ok = await AchievementStore.PrefetchAsync(ids, (done, total) =>
                Dispatcher.BeginInvoke(() => CountText.Text = $"抓成就 {done}/{total}"));
            CountText.Text = $"成就缓存 {ok}/{ids.Count}";
            Toast.Show($"已更新 {ok} 个游戏的成就进度", "ok", 5000);
            Rebuild();
        }
        catch (Exception ex)
        {
            Toast.Show("抓成就失败：" + ex.Message, "error", 6000);
        }
        finally
        {
            AchievementFetchButton.IsEnabled = true;
        }
    }

    private async void FetchTags_Click(object sender, RoutedEventArgs e)
    {
        // 先抓「从没抓过」的；都试过之后，再对「抓过但为空」的强制重试一轮
        var targets = _games.Where(g => !StoreService.HasTriedTags(g.AppId)).Take(120).ToList();
        var forceRetry = false;
        if (targets.Count == 0)
        {
            targets = _games.Where(g => StoreService.GetCachedTags(g.AppId).Count == 0).Take(80).ToList();
            forceRetry = targets.Count > 0;
        }
        if (targets.Count == 0)
        {
            Toast.Show("全部游戏的标签都已抓取过（有标签的不会再抓，空的也没有可重试的了）。", "info", 5000);
            return;
        }

        App.Note("抓取社区标签 / 成就");
        TagFetchButton.IsEnabled = false;
        if (BusyRing != null) BusyRing.IsActive = true;
        ShowProgress($"正在抓标签 0/{targets.Count}…", 0, indeterminate: false);
        var gate = new SemaphoreSlim(6);
        var done = 0;

        var tasks = targets.Select(async g =>
        {
            await gate.WaitAsync();
            try
            {
                await StoreService.GetTagsAsync(g.AppId, forceRetry);
            }
            finally
            {
                gate.Release();
                Interlocked.Increment(ref done);
                if (done % 5 == 0)
                    Dispatcher.BeginInvoke(() =>
                    {
                        CountText.Text = $"抓标签 {done}/{targets.Count}";
                        ShowProgress($"正在抓标签 {done}/{targets.Count}…", done * 100.0 / targets.Count, indeterminate: false);
                    });
            }
        });

        await Task.WhenAll(tasks);
        TagFetchButton.IsEnabled = true;
        if (BusyRing != null) BusyRing.IsActive = false;
        _tagCounts = null;
        BuildTagCombo();
        HideProgress();
        var got = targets.Count(g => StoreService.GetCachedTags(g.AppId).Count > 0);
        Toast.Show($"标签抓取完成：{got}/{targets.Count} 个拿到标签" + (forceRetry ? "（本轮为强制重试）" : ""), "ok", 5000);
        Rebuild();

        // 标签抓完后接着补成就（同一个入口，一次点完）
        if (!string.IsNullOrWhiteSpace(App.Settings.Data.ApiKey))
        {
            var needAch = _games.Where(g => AchievementStore.Get(g.AppId) == null && !AchievementStore.IsFresh(g.AppId))
                .Select(g => g.AppId).Take(400).ToList();
            if (needAch.Count > 0)
            {
                ShowProgress($"正在抓成就 0/{needAch.Count}…", 0, indeterminate: false);
                try
                {
                    await AchievementStore.PrefetchAsync(needAch, (d2, all2) =>
                    {
                        if (d2 % 5 == 0 || d2 == all2)
                            Dispatcher.BeginInvoke(() =>
                            {
                                CountText.Text = $"抓成就 {d2}/{all2}";
                                ShowProgress($"正在抓成就 {d2}/{all2}…", d2 * 100.0 / Math.Max(1, all2), indeterminate: false);
                            });
                    });
                    Toast.Show($"成就也补完了：{needAch.Count} 个游戏", "ok", 5000);
                }
                catch (Exception ex2)
                {
                    Toast.Show("抓成就失败：" + ex2.Message, "error", 6000);
                }
                finally
                {
                    HideProgress();
                }
            }
        }
        else
        {
            Toast.Show("标签已补齐；成就需要先在「设置 → Steam」填 Web API Key。", "info", 6000);
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => ReloadAll();

    /// <summary>把「抓标签 / 抓成就」两个按钮搬到标题行（工具栏右边已经挤不下了）。</summary>
    private void MoveTagButtons()
    {
        try
        {
            var title = FindChildren<TextBlock>(this).FirstOrDefault(tb => tb.Text == "库");
            if (title?.Parent is not Panel host) return;
            if (host.Children.OfType<StackPanel>().Any(sp => (sp.Tag as string) == "tag-buttons")) return;

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 2, 0, 0),
                Tag = "tag-buttons"
            };

            if (TagFetchButton?.Parent is Panel p1) p1.Children.Remove(TagFetchButton);
            if (AchievementFetchButton?.Parent is Panel p2) p2.Children.Remove(AchievementFetchButton);

        if (TagFetchButton != null)
        {
            TagFetchButton.Height = 26;
            TagFetchButton.Padding = new Thickness(10, 0, 10, 0);
            TagFetchButton.Content = "补全数据";
            TagFetchButton.ToolTip = "一次补齐没抓过的：社区标签 + 商店分类 + 成就进度（成就需要 Web API Key）";
            row.Children.Add(TagFetchButton);
        }
        if (AchievementFetchButton != null)
        {
            // 合并进「补全数据」了，这里只是把它从界面上收起来，XAML 里的 Click 处理器仍然保留
            AchievementFetchButton.Visibility = Visibility.Collapsed;
        }













            host.Children.Add(row);
        }
        catch (Exception ex)
        {
            App.LogError(ex, "LibraryPage.MoveTagButtons");
        }
    }

    private void LoginCookie_Click(object sender, RoutedEventArgs e)
    {
        if (!CookieLogin.ShowAndSave(Window.GetWindow(this))) return;
        _ownedLoaded = true;
        KeyHint.Visibility = Visibility.Collapsed;
        ReloadAll();
    }

    /// <summary>
    /// 以前这里把右上角的两个按钮隐藏、再往标题右边塞一份新的；结果是标题查找失败时
    /// 两个按钮全都没了。现在什么都不做，按钮保留在原来的位置。
    /// </summary>
    private void MoveHeaderButtons()
    {
        // 保持原样：按钮由 XAML 提供（库标题右侧那一排）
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

    /// <summary>存储空间改为库页内嵌：不再弹新窗口。</summary>
    /// <summary>存储空间：独立窗口（内嵌版已回退）。</summary>
    private void Storage_Click(object sender, RoutedEventArgs e)
    {
        StorageManager.Show(Window.GetWindow(this));
    }

    /// <summary>分类与收藏：独立窗口（内嵌版已回退）。</summary>
    private void Collections_Click(object sender, RoutedEventArgs e)
    {
        var win = new CollectionsWindow(_games) { Owner = Window.GetWindow(this) };
        win.ShowDialog();
        Rebuild();
    }

}

public class IdleItem : Observable
{
    public IdleEntry Entry { get; }
    public long AppId => Entry.AppId;
    public string Name => Entry.Name;
    public ImageSource? Cover { get; private set; }
    public string GamePath { get; private set; }

    private bool _running;
    private DateTime _startedAt;
    private double _baseMinutes;

    public IdleItem(IdleEntry entry, ImageSource? cover, string name, string gamePath)
    {
        Entry = entry;
        Cover = cover;
        GamePath = gamePath;
        _baseMinutes = entry.AccruedMinutes;
    }

    public bool Running => _running;

    /// <summary>库数据刷新后补上封面/安装路径，但**不动**运行状态（Running / 起始时间）。</summary>
    public void UpdateGame(ImageSource? cover, string gamePath)
    {
        if (!ReferenceEquals(Cover, cover))
        {
            Cover = cover;
            Raise(nameof(Cover));
        }
        if (!string.Equals(GamePath, gamePath, StringComparison.Ordinal))
        {
            GamePath = gamePath;
            Raise(nameof(GamePath));
        }
    }

    public string ActionText => _running ? "暂停" : "开始";
    public string StatusText
    {
        get
        {
            var total = TotalMinutes;
            var mode = Entry.Mode switch
            {
                "Hours" => $"限时 {Entry.Hours:0.#} 小时",
                "UntilTotal" => $"挂到累计 {Entry.TargetHours:0.#} 小时",
                _ => "一直挂"
            };
            var state = _running ? "进行中" : "已暂停";
            return $"{state} · {total / 60.0:F1} 小时 · {mode}";
        }
    }

    public double TotalMinutes => _running
        ? _baseMinutes + (DateTime.Now - _startedAt).TotalMinutes
        : _baseMinutes;

    public bool ShouldStop
    {
        get
        {
            if (!_running) return false;
            var total = TotalMinutes;
            return Entry.Mode switch
            {
                "Hours" => (total - _baseMinutes) >= Entry.Hours * 60,
                "UntilTotal" => total >= Entry.TargetHours * 60,
                _ => false
            };
        }
    }

    public void MarkStarted()
    {
        _running = true;
        _startedAt = DateTime.Now;
        Raise(nameof(Running));
        Raise(nameof(ActionText));
        Raise(nameof(StatusText));
    }

    public void MarkStopped()
    {
        if (_running)
        {
            _baseMinutes += (DateTime.Now - _startedAt).TotalMinutes;
            Entry.AccruedMinutes = _baseMinutes;
        }
        _running = false;
        Raise(nameof(Running));
        Raise(nameof(ActionText));
        Raise(nameof(StatusText));
    }

    public void Refresh() => Raise(nameof(StatusText));
}

public static class IdleService
{
    public static void Start(long appId) => SteamContext.LaunchGame(appId);

    public static void Stop(long appId, string gamePath)
    {
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (string.IsNullOrEmpty(gamePath)) break;
                    var path = p.MainModule?.FileName;
                    if (path != null && path.StartsWith(gamePath, StringComparison.OrdinalIgnoreCase))
                        p.Kill(true);
                }
                catch
                {
                    // 访问被拒绝的进程跳过
                }
            }
        }
        catch
        {
            // 拿不到进程列表就算了
        }
    }
}
