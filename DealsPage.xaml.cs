using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SteamHelper;

public class DealItem
{
    public long AppId { get; set; }
    public string Name { get; set; } = "";
    public ImageSource? Cover { get; set; }
    public int Percent { get; set; }
    public string Final { get; set; } = "";
    public string Original { get; set; } = "";
    public bool IsLowest { get; set; }
    public int FinalCents { get; set; }
    public string Reason { get; set; } = "";   // 推荐理由（命中的标签）
}

public partial class DealsPage : UserControl, IRefreshable
{
    private readonly List<DealItem> _all = new();
    private bool _busy;

    public DealsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => BuildViewChips();   // 视觉树要在 Loaded 之后才建好
        Loaded += (_, _) => _ = EnsureBrowseAsync("");   // 搜索框空的时候先显示 Steam 热销榜
        FilterCombo.SelectedIndex = 0;
        _searchDebounce.Tick += SearchDebounce_Tick;
    }

    /// <summary>切回购买页时把上一次的搜索词与筛选清掉，避免残留导致看不见列表。</summary>
    public void Refresh()
    {
        try
        {
            if (SearchBox != null && !string.IsNullOrEmpty(SearchBox.Text)) SearchBox.Text = "";
            if (PriceFilter != null) PriceFilter.Text = "";
            if (FilterCombo != null && FilterCombo.SelectedIndex != 0) FilterCombo.SelectedIndex = 0;
            _searchKeyword = "";
            _searchResult.Clear();
        }
        catch { }

        _ = LoadAsync();
    }

    // 说明：这里原来有一套 _history / LoadHistory / SaveHistory，按 Dictionary<string,int>
    // 读写的却是 PriceHistory 的 Dictionary<string,List<Point>> 文件——反序列化必然失败，
    // 而且 SaveHistory 一旦被调用就会把价格史覆盖成错误结构（死代码，已删）。
    // 「史低」统一走 PriceHistory / PriceSeries。

    private async Task LoadAsync()
    {
        // 愿望单整条链路已经移除了：这里只剩「热销榜 + 新品」这一种浏览数据
        if (_busy) return;
        _busy = true;
        try
        {
            await EnsureBrowseAsync("");
        }
        catch (Exception ex)
        {
            ShowHint("出错了", ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    // 统一用 PriceHistory.ParseCents：这里的本地实现会把整串数字拼起来，
    // 「-50% ¥ 35」会变成 5035 分。一处解析口径，避免两个页面两个价。
    private static int ParseCents(string formatted) => PriceHistory.ParseCents(formatted);

    private void Price_Changed(object sender, TextChangedEventArgs e)
    {
        // 不能带 _all.Count == 0：热销/新品是另一条数据源，_all 为空时价格框点了会没反应
        if (!IsLoaded) return;
        Render();
    }

    private void ShowHint(string title, string text)
    {
        HintCard.Visibility = Visibility.Visible;
        HintTitle.Text = title;
        HintText.Text = text;
        StatusText.Text = "";
        DealPanel.Children.Clear();
    }

    private readonly List<DealItem> _specials = new();
    private bool _specialsLoaded;

    /// <summary>左上角「全部 / 愿望单」标签：纯代码插入，不动 XAML 结构；下拉框隐藏。</summary>
    private void BuildViewChips()
    {
        try
        {
            if (ViewCombo == null) return;
            // 找到标题「折扣」所在的容器，把标签放到标题右侧（和库页同一套做法）
            var title = FindChildren<TextBlock>(this).FirstOrDefault(tb => tb.Text == "购买" || tb.Text == "折扣");
            if (title?.Parent is not Panel host) return;
            title.Text = "购买";

            ViewCombo.Visibility = Visibility.Collapsed;

            if (host.Children.OfType<StackPanel>().Any(sp => (sp.Tag as string) == "deal-chips-wrap")) return;
            var chips = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 6, 0, 0),
                Tag = "deal-chips"
            };
            var all = new RadioButton
            {
                Content = "全部",
                Style = (Style)FindResource("Chip"),
                GroupName = "dealview",
                IsChecked = true,
                Margin = new Thickness(0, 0, 8, 0)
            };
            var wish = new RadioButton
            {
                Content = "收藏",
                Style = (Style)FindResource("Chip"),
                GroupName = "dealview"
            };

            all.Checked += (_, _) => { _recommendMode = false; _watchMode = false; _storeMode = true; Render(); };
            wish.Checked += (_, _) => { _recommendMode = false; _storeMode = false; _watchMode = true; Render(); _ = EnsureWatchAsync(); };

            var rec = new RadioButton
            {
                Content = "推荐",
                Style = (Style)FindResource("Chip"),
                GroupName = "dealview",
                Margin = new Thickness(8, 0, 0, 0)
            };
            rec.Checked += (_, _) =>
            {
                _recommendMode = true;
                _storeMode = false;
                Render();
                _ = EnsureRecommendAsync();
            };

            chips.Children.Add(all);
            chips.Children.Add(rec);
            chips.Children.Add(wish);

            // 两行分开：上面是「全部 / 推荐 / 收藏」，下面是「换一批 + 标签」。
            // 以前两行塞进同一个横向 StackPanel，窗口一窄就挤在一起、还被裁掉。
            var wrap = new StackPanel { Tag = "deal-chips-wrap" };
            wrap.Children.Add(chips);

            var tools = BuildRecommendTools();
            if (tools != null) wrap.Children.Add(tools);

            host.Children.Add(wrap);
        }
        catch (Exception ex)
        {
            App.LogError(ex, "DealsPage.BuildViewChips");
        }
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

    private void View_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || DealPanel == null || ViewCombo == null) return;
        if (ViewCombo.SelectedIndex == 1 && !_specialsLoaded) _ = LoadSpecialsAsync();
        Render();
    }

    private async Task LoadSpecialsAsync()
    {
        _specialsLoaded = true;
        StatusText.Text = "正在取商店特惠…";
        try
        {
            var text = await Http.StoreGetAsync("/api/featuredcategories?cc=cn&l=schinese", TimeSpan.FromSeconds(12));
            if (string.IsNullOrWhiteSpace(text)) { StatusText.Text = "特惠列表取不到。"; return; }

            using var doc = System.Text.Json.JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("specials", out var sp) ||
                !sp.TryGetProperty("items", out var items) || items.ValueKind != System.Text.Json.JsonValueKind.Array)
            { StatusText.Text = "特惠列表格式变了。"; return; }

            foreach (var it in items.EnumerateArray())
            {
                try
                {
                    var id = it.TryGetProperty("id", out var idEl) ? idEl.GetInt64() : 0;
                    var name = it.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    var final = it.TryGetProperty("final_price", out var fEl) ? fEl.GetInt32() : 0;
                    var orig = it.TryGetProperty("original_price", out var oEl) ? oEl.GetInt32() : 0;
                    var disc = it.TryGetProperty("discount_percent", out var dEl) ? dEl.GetInt32() : 0;
                    if (id <= 0 || string.IsNullOrEmpty(name)) continue;

                    _specials.Add(new DealItem
                    {
                        AppId = id,
                        Name = name,
                        Cover = CoverLoader.Load(id),
                        Percent = disc,
                        FinalCents = final,
                        Original = orig > 0 ? (orig / 100.0).ToString("0.00") : ""
                    });
                }
                catch { }
            }

            StatusText.Text = $"商店特惠 {_specials.Count} 个";
        }
        catch (Exception ex)
        {
            StatusText.Text = "特惠加载失败：" + ex.Message;
        }
    }
    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        // 每敲一个字符就发一次 Steam 搜索：既容易被限流，也会出现「旧请求回来得晚，
        // 把新结果盖掉」。这里等用户停手 300ms 再发。
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    private readonly System.Windows.Threading.DispatcherTimer _searchDebounce =
        new() { Interval = TimeSpan.FromMilliseconds(300) };

    private void SearchDebounce_Tick(object? sender, EventArgs e)
    {
        _searchDebounce.Stop();
        var keyword = (SearchBox.Text ?? "").Trim();
        _ = EnsureBrowseAsync(keyword);
        Render();
    }

    private readonly List<DealItem> _hot = new();
    private bool _recommendMode;
    private bool _watchMode;
    private bool _storeMode = true;          // true = 全部（热销+新品）；false = 愿望单
    private readonly List<DealItem> _newReleases = new();
    private HashSet<long>? _ownedIds;

    /// <summary>库里已购的 appid 集合（懒加载）。</summary>
    private HashSet<long> OwnedIds => _ownedIds ??= new HashSet<long>(
        LibraryService.LoadAll().Select(g => g.AppId));
    private readonly List<DealItem> _recommended = new();
    private bool _recommendLoaded;
    private bool _hotLoaded;
    private string _searchKeyword = "";
    private readonly List<DealItem> _searchResult = new();
    private bool _searching;

    /// <summary>搜索框空 → 拉 Steam 热销榜；有词 → 拉 Steam 商店搜索。</summary>
    private async Task EnsureBrowseAsync(string keyword)
    {
        if (keyword.Length == 0)
        {
            if (_hotLoaded) return;
            _hotLoaded = true;
            try
            {
                var json = await Http.StoreGetAsync("/api/featuredcategories?cc=cn&l=schinese", TimeSpan.FromSeconds(15));
                if (string.IsNullOrWhiteSpace(json)) return;
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("top_sellers", out var ts) ||
                    !ts.TryGetProperty("items", out var items) || items.ValueKind != System.Text.Json.JsonValueKind.Array) return;

                foreach (var it in items.EnumerateArray())
                {
                    var id = it.TryGetProperty("id", out var idEl) ? idEl.GetInt64() : 0;
                    if (id <= 0) continue;
                    var name = it.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var finalCents = it.TryGetProperty("final_price", out var fp) ? fp.GetInt32() : 0;
                    var percent = it.TryGetProperty("discount_percent", out var dp) ? dp.GetInt32() : 0;
                    _hot.Add(new DealItem
                    {
                        AppId = id,
                        Name = name,
                        FinalCents = finalCents,
                        Percent = percent,
                        Final = finalCents > 0 ? "¥ " + (finalCents / 100.0).ToString("F2") : "—"
                    });
                }

                // 新品（同一个 JSON 里的 new_releases）
                if (doc.RootElement.TryGetProperty("new_releases", out var nr) &&
                    nr.TryGetProperty("items", out var nitems) && nitems.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    foreach (var it in nitems.EnumerateArray())
                    {
                        var id = it.TryGetProperty("id", out var idEl) ? idEl.GetInt64() : 0;
                        if (id <= 0 || _newReleases.Any(x => x.AppId == id)) continue;
                        var name = it.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                        var finalCents = it.TryGetProperty("final_price", out var fp) ? fp.GetInt32() : 0;
                        var percent = it.TryGetProperty("discount_percent", out var dp) ? dp.GetInt32() : 0;
                        _newReleases.Add(new DealItem
                        {
                            AppId = id,
                            Name = name,
                            FinalCents = finalCents,
                            Percent = percent,
                            Final = finalCents > 0 ? "¥ " + (finalCents / 100.0).ToString("F2") : "—"
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                App.LogError(ex, "DealsPage.HotSellers");
            }
            Render();
            return;
        }

        if (keyword == _searchKeyword) return;
        _searchKeyword = keyword;
        _searching = true;
        _searchResult.Clear();
        try
        {
            var url = "/api/storesearch/?term=" + Uri.EscapeDataString(keyword) + "&cc=cn&l=schinese";
            var json = await Http.StoreGetAsync(url, TimeSpan.FromSeconds(15));
            if (!string.IsNullOrWhiteSpace(json))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    foreach (var it in items.EnumerateArray())
                    {
                        var id = it.TryGetProperty("id", out var idEl) ? idEl.GetInt64() : 0;
                        if (id <= 0) continue;
                        var name = it.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                        var cents = 0;
                        var percent = 0;
                        if (it.TryGetProperty("price", out var pr) && pr.ValueKind == System.Text.Json.JsonValueKind.Object)
                        {
                            if (pr.TryGetProperty("final", out var f)) cents = f.GetInt32();
                            if (pr.TryGetProperty("discount_percent", out var d2)) percent = d2.GetInt32();
                        }
                        _searchResult.Add(new DealItem
                        {
                            AppId = id,
                            Name = name,
                            FinalCents = cents,
                            Percent = percent,
                            Final = cents > 0 ? "¥ " + (cents / 100.0).ToString("F2") : "—"
                        });
                    }
                }
            }
        }
        catch (Exception ex)
        {
            App.LogError(ex, "DealsPage.StoreSearch");
        }
        finally
        {
            _searching = false;
        }
        Render();
    }
    /// <summary>同类推荐：用库里玩得最久的游戏的标签去匹配正在打折的游戏。</summary>
    private async Task EnsureRecommendAsync()
    {
        if (_recommendLoaded) { Render(); return; }
        if (_specials.Count == 0 && !_specialsLoaded)
        {
            _specialsLoaded = true;
            await LoadSpecialsAsync();
        }

        _recommendLoaded = true;
        try
        {
            var seeds = LibraryService.LoadAll()
                .OrderByDescending(g => g.PlaytimeMinutes)
                .Take(40)
                .ToList();

            var tagCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in seeds)
                foreach (var tag in StoreService.GetCachedTags(s.AppId))
                    tagCount[tag] = tagCount.TryGetValue(tag, out var c) ? c + 1 : 1;

            var top = tagCount.OrderByDescending(kv => kv.Value).Take(8).Select(kv => kv.Key).ToList();

            // 特惠游戏的标签还没抓过 → 先按折扣取前 30 个补抓一次，否则永远匹配不到
            var needTags = _specials.OrderByDescending(x => x.Percent).Take(60)
                .Where(x => StoreService.GetCachedTags(x.AppId).Count == 0).ToList();
            if (needTags.Count > 0)
            {
                StatusText.Text = $"正在补抓 {needTags.Count} 个特惠游戏的标签…";
                using var gate = new SemaphoreSlim(6);
                var jobs = needTags.Select(async x =>
                {
                    await gate.WaitAsync();
                    try { await StoreService.GetTagsAsync(x.AppId); } catch { }
                    finally { gate.Release(); }
                });
                await Task.WhenAll(jobs);
            }

            var scored = new List<(DealItem item, int score, string reason)>();
            foreach (var d in _specials)
            {
                var tags = StoreService.GetCachedTags(d.AppId);
                var hit = tags.Where(t => top.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList();
                if (hit.Count == 0) continue;
                scored.Add((d, hit.Count, hit[0]));
                d.Reason = hit[0];
            }

            _recommended.Clear();
            _recommended.AddRange(scored.OrderByDescending(x => x.score).ThenByDescending(x => x.item.Percent)
                .Select(x => x.item).Take(120));
        }
        catch (Exception ex)
        {
            App.LogError(ex, "DealsPage.Recommend");
        }
        Render();
    }

    private void Render()
    {
        if (!IsLoaded) return;
        if (DealPanel == null || SearchBox == null || StatusText == null) return;
        if (PriceFilter == null || FilterCombo == null || FetchBar == null || ViewCombo == null) return;

        // 无论走哪条分支都先清空：以前推荐分支不清，切到「全部」时旧卡片还在，就叠在一起了
        DealPanel.Children.Clear();
        ResetCoverQueue();

        // 已拥有过滤：开关在标签行（默认开），三处数据源都过一遍
        bool Hidden(DealItem x) => App.Settings.Data.DealsHideOwned && OwnedIds.Contains(x.AppId);

        // 推荐模式优先：命中就直接渲染推荐，绝不落到愿望单
        if (_recommendMode)
        {
            // 有自定义标签时用「推荐 + 全站折扣」合并池，否则只看推荐池
            var pool = FilterByCustomTags(_customTags.Length > 0 ? CombinedPool() : _recommended)
                .Where(x => !Hidden(x)).ToList();
            if (pool.Count == 0)
            {
                StatusText.Text = _recommendLoaded
                    ? (_customTags.Length > 0
                        ? $"当前标签「{_customTags}」下没有匹配的折扣，换个标签或点「换一批」。"
                        : "还没有可推荐的同类型折扣：先在库里点「抓标签」，再回这里点「刷新」。")
                    : "正在按你库里的标签匹配同类折扣…";
                return;
            }

            // 「换一批」用偏移轮转：每次看 20 个，点一次往后挪 20，到头绕回
            const int pageSize = 20;
            var start = _recommendOffset % pool.Count;
            var batch = new List<DealItem>();
            for (var i = 0; i < pageSize && i < pool.Count; i++)
                batch.Add(pool[(start + i) % pool.Count]);

            StatusText.Text = $"同类推荐 {pool.Count} 个（{start + 1}–{start + batch.Count}）"
                + (_customTags.Length > 0 ? $" · 标签：{_customTags}" : "");
            foreach (var d in batch) DealPanel.Children.Add(BuildCard(d));
            return;
        }

        DealPanel.Children.Clear();
        if (_watchMode) { RenderWatch(); return; }

        DealPanel.Children.Clear();
        IEnumerable<DealItem> list = _all.OrderByDescending(d => d.Percent);
        var view = ViewCombo?.SelectedIndex ?? 0;
        list = view switch
        {
            1 => _specials.OrderByDescending(d => d.Percent),
            2 => list.Where(d => d.Percent > 0),
            _ => list
        };

        list = FilterCombo.SelectedIndex switch
        {
            1 => list.Where(d => d.Percent == 0),          // 无折扣
            2 => list.Where(d => d.Percent > 0),           // 全部折扣
            3 => list.Where(d => d.Percent >= 50),         // 50% 以上
            4 => list.Where(d => d.IsLowest),              // 仅史低
            _ => list                                       // 全部游戏
        };

        var keyword = (SearchBox.Text ?? "").Trim();
        if (keyword.Length > 0)
            list = list.Where(d => (d.Name ?? "").Contains(keyword, StringComparison.OrdinalIgnoreCase));

        var priceText = PriceFilter.Text.Trim();
        if (decimal.TryParse(priceText, out var maxYuan) && maxYuan > 0)
            list = list.Where(d => d.FinalCents > 0 && d.FinalCents <= maxYuan * 100);

        var keywordNow = (SearchBox.Text ?? "").Trim();
        if (keywordNow.Length > 0)
        {
            // 搜索结果顶掉一切
            var hits = _searchResult.Take(40).ToList();
            foreach (var d in hits) DealPanel.Children.Add(BuildCard(d));
            StatusText.Text = _searching
                ? $"正在搜索「{keywordNow}」…"
                : hits.Count == 0 ? $"商店里没搜到「{keywordNow}」。" : $"商店搜索「{keywordNow}」：{hits.Count} 个";
            return;
        }

        // 「全部」= Steam 热销榜 + 新品；「愿望单」才列愿望单
        if (_storeMode)
        {
            // 顶部的筛选 / 价格 / 关键词对热销与新品同样要生效，直接作用在它们自己身上。
            // 过去这里拿 _all（折扣列表 / 愿望单）当白名单，而「全部」模式的 _hot/_newReleases
            // 是独立取回来的：访问过「收藏」再回来，热销和新品会被裁剪成只剩收藏里的几个，看起来像空的。
            IEnumerable<DealItem> ApplyFilters(IEnumerable<DealItem> src)
            {
                var q = src.Where(d => !Hidden(d));
                var filterIndex = FilterCombo.SelectedIndex;
                q = filterIndex switch
                {
                    1 => q.Where(d => d.Percent == 0),
                    2 => q.Where(d => d.Percent > 0),
                    3 => q.Where(d => d.Percent >= 50),
                    4 => q.Where(d => d.IsLowest),
                    _ => q
                };
                if (decimal.TryParse(priceText, out var cap) && cap > 0)
                    q = q.Where(d => d.FinalCents > 0 && d.FinalCents <= cap * 100);
                return q;
            }

            var hot = ApplyFilters(_hot).Take(10).ToList();
            var fresh = ApplyFilters(_newReleases).Take(10).ToList();

            var shown = 0;
            if (hot.Count > 0)
            {
                DealPanel.Children.Add(SectionHeader("Steam 热销榜"));
                foreach (var d in hot) { DealPanel.Children.Add(BuildCard(d)); shown++; }
            }
            if (fresh.Count > 0)
            {
                DealPanel.Children.Add(SectionHeader("Steam 新品"));
                foreach (var d in fresh) { DealPanel.Children.Add(BuildCard(d)); shown++; }
            }
            if (shown > 0)
            {
                StatusText.Text = $"热销 {hot.Count} 个 · 新品 {fresh.Count} 个" +
                    (hot.Count < _hot.Count || fresh.Count < _newReleases.Count ? "（已按上面的筛选过滤）" : "");
                return;
            }

            StatusText.Text = _hot.Count == 0 && _newReleases.Count == 0
                ? "还没有取到热销与新品，点右上角「刷新」。"
                : "这个筛选下热销与新品都被滤掉了，换成「全部游戏」试试。";
            return;
        }
        else if (list.Any())
        {
            DealPanel.Children.Add(SectionHeader("我的愿望单"));
        }

        foreach (var d in list.Take(60)) DealPanel.Children.Add(BuildCard(d));
        if (DealPanel.Children.Count == 0)
            StatusText.Text = "这个筛选下没有结果。";
    }

    /// <summary>分组标题：在 WrapPanel 里必须占满一整行，否则卡片会绕到标题右边并压住文字。</summary>
    private Border SectionHeader(string text) => new()
    {
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(4, 12, 4, 8),
        Margin = new Thickness(2, 4, 2, 0),
        Width = Math.Max(240, (DealPanel?.ActualWidth ?? 900) - 28),
        Child = new TextBlock
        {
            Text = text,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["TextSecondary"]
        }
    };
    private Border BuildCard(DealItem d)
    {
        // 「史低」标记：跟**今天之前**的历史最低比（过去 IsLowest 从头到尾没人赋值，
        // 于是「仅史低」筛选永远空、卡片上的「本机记录新低」也永远不出现）。
        var pastLow = PriceHistory.LowestCentsBeforeToday(d.AppId);
        d.IsLowest = pastLow > 0 && d.FinalCents > 0 && d.FinalCents < pastLow;

        var image = new Image { Source = d.Cover, Stretch = Stretch.UniformToFill, Height = 200 };
        if (d.Cover == null) TrackCover(d, image);   // 商店里的游戏本机没有缓存，走 CDN 异步补图
        var coverBorder = new Border
        {
            CornerRadius = new CornerRadius(11, 11, 0, 0),
            ClipToBounds = true,
            Background = (Brush)FindResource("HoverBg"),
            Child = CoverLetter.Wrap(image, d.Name, 34)   // 图没来时显示名字首字母
        };

        var discount = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x7D)),
            Padding = new Thickness(6, 2, 6, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock
            {
                Text = $"-{d.Percent}%",
                Foreground = Brushes.White,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold
            }
        };

        var priceRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 6, 10, 0) };
        // 没有折扣时不显示 -0% 角标，只显示价格
        if (d.Percent > 0) priceRow.Children.Add(discount);

        var priceText = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(d.Final) ? "—" : d.Final,
            Foreground = (Brush)FindResource("TextPrimary"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(8, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        priceRow.Children.Add(priceText);

        // 原价加删除线（以前只是一行普通小字，和现价分不清哪个是原价）
        var original = d.Original?.Trim() ?? "";
        if (d.Percent > 0 && original.Length > 0)
            priceRow.Children.Add(StruckPrice("¥" + original));

        var sub = new TextBlock
        {
            Text = !string.IsNullOrEmpty(d.Reason) ? $"因为你玩过「{d.Reason}」类" : (d.IsLowest ? "本机记录新低" : d.Original),
            FontSize = 10.5,
            Margin = new Thickness(10, 3, 10, 9),
            Foreground = d.IsLowest ? new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x7D))
                                    : (Brush)FindResource("TextSecondary"),
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var panel = new StackPanel();
        panel.Children.Add(WithOwnedBadge(coverBorder, d.AppId));   // 角标叠在封面上，不再挤名字
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 8, 10, 0) };
        nameRow.Children.Add(new TextBlock
        {
            Text = d.Name,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimary"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 120
        });



        panel.Children.Add(nameRow);
        panel.Children.Add(priceRow);
        panel.Children.Add(sub);

        // 商店列表没给价格（「—」）的，用详情补一次
        if (string.IsNullOrWhiteSpace(d.Final) || d.Final == "—")
            _ = FillPriceAsync(d, priceText, null);

        var card = new Border
        {
            Style = (Style)FindResource("Card"),
            Width = 178,
            Margin = new Thickness(5),
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(12),
            Cursor = Cursors.Hand,
            Child = panel
        };

        card.MouseLeftButtonUp += (_, _) =>
        {
            // 统一走浏览器：Steam 客户端的购买/注册表那一套在提权环境里容易出岔子（0xc0000142、注册表路径不可写）
            Shell.Open($"https://store.steampowered.com/app/{d.AppId}/");
            Toast.Show($"已在浏览器打开「{d.Name}」的购买页。", "info");
        };

        // 注意：这里曾经误粘成「两行同样的 +=」——第二行变成了外层 lambda 的表达式体，
        // 编译能过，但第一次右键不会弹菜单，而且每右键一次就往 card 上多挂一个处理器。
        card.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;

            // 通用项（启动/安装、打开商店页、复制名字与 AppID）走统一构建器，
            // 这里只追加购买页特有的三项，保证三个页面的菜单文字一致。
            var opts = new GameContextMenu.Options
            {
                AppId = d.AppId,
                Name = d.Name,
                Installed = OwnedIds.Contains(d.AppId),
                Owner = Window.GetWindow(this)
            };
            opts.Extra.Add(("查看详情与价格曲线", () => ShowDetail(d)));
            opts.Extra.Add((Watchlist.Has(d.AppId) ? "取消收藏" : "收藏并关注价格", () =>
            {
                if (Watchlist.Has(d.AppId)) { Watchlist.Remove(d.AppId); Toast.Show("已取消收藏", "info"); }
                else { Watchlist.Add(d.AppId, d.Name); Toast.Show("已收藏，可在「收藏」里看", "ok", 4000); }
                if (_watchMode) RenderWatch();
            }));
            opts.Extra.Add(("设置降价提醒…", () => PromptTarget(d)));

            var menu = GameContextMenu.Build(opts);
            menu.PlacementTarget = card;
            menu.IsOpen = true;
            menu.IsOpen = true;
        };
        card.MouseLeave += (_, _) => card.Background = (Brush)FindResource("CardBg");
        return card;
    }

    private void RenderWatch()
    {
        DealPanel.Children.Clear();
        var items = Watchlist.All;
        if (items.Count == 0)
        {
            StatusText.Text = "收藏是空的：在「全部」或「推荐」里对卡片右键 →「收藏并关注价格」。";
            return;
        }

        DealPanel.Children.Add(SectionHeader($"我的收藏（{items.Count}）"));
        foreach (var it in items)
        {
            var d = _all.FirstOrDefault(x => x.AppId == it.AppId) ?? new DealItem { AppId = it.AppId, Name = it.Name };
            if (string.IsNullOrWhiteSpace(d.Name)) d.Name = it.Name;
            DealPanel.Children.Add(BuildCard(d));
        }

        var targets = items.Count(x => x.TargetCents > 0);
        var hits = items.Count(x =>
        {
            var cents = _all.FirstOrDefault(t => t.AppId == x.AppId)?.FinalCents ?? 0;
            return x.TargetCents > 0 && cents > 0 && cents <= x.TargetCents;
        });
        StatusText.Text = $"收藏 {items.Count} 个" + (targets > 0 ? $" · {targets} 个设了降价提醒 · 现在 {hits} 个到价" : " · 右键卡片可设降价提醒");
    }

    /// <summary>把收藏里的游戏补齐价格（缺详情的抓一次），顺便记价格曲线与提醒。</summary>
    private async Task EnsureWatchAsync()
    {
        var items = Watchlist.All;
        if (items.Count == 0) { RenderWatch(); return; }

        var ids = items.Select(x => x.AppId).ToList();
        var missing = ids.Where(id => StoreService.GetCached(id) == null).Take(80).ToList();
        if (missing.Count > 0)
        {
            StatusText.Text = $"正在取收藏里 {missing.Count} 个游戏的价格…";
            using var gate = new SemaphoreSlim(6);
            await Task.WhenAll(missing.Select(async id =>
            {
                await gate.WaitAsync();
                try { await StoreService.GetAsync(id); } catch { } finally { gate.Release(); }
            }));
        }

        foreach (var it in items)
        {
            var d = StoreService.GetCached(it.AppId);
            if (d == null || !d.Loaded) continue;

            var cents = ParseCents(d.Price);
            var card = _all.FirstOrDefault(x => x.AppId == it.AppId);
            if (card == null)
            {
                card = new DealItem { AppId = it.AppId, Name = d.Name };
                _all.Add(card);
            }
            card.Name = d.Name;
            card.Final = d.Price;
            card.Original = d.OriginalPrice;
            card.Percent = d.DiscountPercent;
            card.FinalCents = cents;
            card.Cover ??= CoverLoader.Load(it.AppId);

            if (cents > 0)
            {
                PriceSeries.Record(it.AppId, cents);
                Watchlist.CheckAlert(it.AppId, d.Name, cents);
            }
        }

        RenderWatch();
    }

    /// <summary>详情弹窗：现价、折扣、本机记录的最低点、价格曲线，还能顺手收藏/设提醒。</summary>
    private void ShowDetail(DealItem d)
    {
        var det = StoreService.GetCached(d.AppId);
        var cents = d.FinalCents > 0 ? d.FinalCents : ParseCents(det?.Price ?? d.Final);
        var lowest = PriceSeries.Lowest(d.AppId);
        if (d.IsLowest && cents > 0) lowest = cents;

        var win = new Window
        {
            Title = d.Name,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Background = (Brush)FindResource("PanelBg")
        };

        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = d.Name,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("TextPrimary")
        });

        var priceLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        if (d.Percent > 0)
            priceLine.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x7D)),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(0, 0, 8, 0),
                Child = new TextBlock { Text = $"-{d.Percent}%", Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold }
            });
        priceLine.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(d.Final) ? "—" : d.Final,
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("TextPrimary")
        });
        if (!string.IsNullOrWhiteSpace(d.Original) && d.Original != d.Final)
            priceLine.Children.Add(new TextBlock
            {
                Text = d.Original,
                FontSize = 12,
                Margin = new Thickness(8, 4, 0, 0),
                Foreground = (Brush)FindResource("TextSecondary"),
                TextDecorations = TextDecorations.Strikethrough
            });
        panel.Children.Add(priceLine);

        var facts = new TextBlock
        {
            FontSize = 11.5,
            Margin = new Thickness(0, 8, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("TextSecondary")
        };
        var own = OwnedIds.Contains(d.AppId) ? " · 库里已有" : "";
        facts.Text = $"本机记录的最低：{(lowest > 0 ? "¥" + (lowest / 100.0).ToString("F2") : "还没记到")}{own}" +
                     $"\nAppID {d.AppId} · 价格来自商店详情缓存（{det?.Price ?? "未知"}）";
        panel.Children.Add(facts);

        var chartLabel = new TextBlock { Text = "价格曲线", FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 6), Foreground = (Brush)FindResource("TextPrimary") };
        panel.Children.Add(chartLabel);
        panel.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = (Brush)FindResource("AppBg"),
            Padding = new Thickness(8),
            Child = MiniChart.Build(PriceSeries.Series(d.AppId), 400, 100)
        });

        var watchText = new TextBlock { FontSize = 11.5, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("TextSecondary") };
        var w = Watchlist.Get(d.AppId);
        watchText.Text = w == null ? "还没收藏这个游戏。" : $"已收藏{(w.TargetCents > 0 ? $"，低于 ¥{w.TargetCents / 100.0:F2} 时提醒你" : "，可以设个降价提醒")}。";
        panel.Children.Add(watchText);

        var buttons = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        Button Mk(string text, string style, Action click)
        {
            var b = new Button
            {
                Content = text,
                Style = (Style)FindResource(style),
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(14, 7, 14, 7)
            };
            b.Click += (_, _) => click();
            return b;
        }

        buttons.Children.Add(Mk("打开购买页", "PrimaryButton", () =>
        {
            Shell.Open($"https://store.steampowered.com/app/{d.AppId}/");
            Toast.Show("已在浏览器打开商店页", "info");
        }));
        buttons.Children.Add(Mk(Watchlist.Has(d.AppId) ? "取消收藏" : "收藏", "GhostButton", () =>
        {
            if (Watchlist.Has(d.AppId)) { Watchlist.Remove(d.AppId); Toast.Show("已取消收藏", "info"); }
            else { Watchlist.Add(d.AppId, d.Name); Toast.Show("已收藏", "ok"); }
            win.Close();
            if (_watchMode) RenderWatch();
        }));
        buttons.Children.Add(Mk("设降价提醒…", "GhostButton", () =>
        {
            win.Close();
            PromptTarget(d);
        }));
        buttons.Children.Add(Mk("关闭", "GhostButton", () => win.Close()));

        panel.Children.Add(buttons);
        win.Content = panel;
        win.ShowDialog();
    }

    /// <summary>设置「低于多少元提醒」。填 0 表示关掉提醒。</summary>
    private void PromptTarget(DealItem d)
    {
        var current = Watchlist.Get(d.AppId);
        var dlg = new PromptDialog("降价提醒", $"「{d.Name}」低于多少元时提醒你？填 0 关掉提醒。")
        {
            Owner = Window.GetWindow(this)
        };
        if (dlg.ShowDialog() != true) return;

        var text = (dlg.Value ?? "").Trim().Replace("¥", "").Replace("￥", "");
        if (!decimal.TryParse(text, out var yuan) || yuan < 0)
        {
            Toast.Show("没看懂这个数字，没改。", "error");
            return;
        }

        if (!Watchlist.Has(d.AppId)) Watchlist.Add(d.AppId, d.Name);
        Watchlist.SetTarget(d.AppId, (int)Math.Round(yuan * 100));

        if (yuan <= 0) Toast.Show("已关掉降价提醒", "info");
        else Toast.Show($"已设定：低于 ¥{yuan:F2} 时提醒你", "ok", 5000);

        if (_watchMode) RenderWatch();
        else if (current != null) Render();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        _hotLoaded = false;
        _recommendLoaded = false;
        _specialsLoaded = false;
        _searchKeyword = "";
        _hot.Clear();
        _recommended.Clear();
        _specials.Clear();
        _ = LoadAsync();
        if (_recommendMode) _ = EnsureRecommendAsync();
        else _ = EnsureBrowseAsync("");
    }

    private void Filter_Changed(object sender, SelectionChangedEventArgs e)
    {
        // 同上：_all 为空（还没取收藏 / 愿望单）时，筛选对热销榜与新品同样要生效
        if (!IsLoaded) return;
        Render();
    }

    private void GoSettings_Click(object sender, RoutedEventArgs e)
    {
        if (CookieLogin.ShowAndSave(Window.GetWindow(this)))
        {
            _ = LoadAsync();
            return;
        }
        if (Window.GetWindow(this) is MainWindow w) w.OpenSettingsPage();
    }
}
