using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SteamHelper;

public class FriendVm
{
    public string Name { get; set; } = "";
    public string State { get; set; } = "";
    public ImageSource? Avatar { get; set; }
}

public partial class MinePage : UserControl, IRefreshable
{
    private readonly DispatcherTimer _timer;
    private bool _syncingAccount;
    private List<GameEntry> _games = new();
    private int _gamesCount;
    private int _installedCount;
    private long _minutes;

    public MinePage()
    {
        InitializeComponent();
        Loaded += (_, _) => AddValueCard();
        CookieSync.Progress += OnSyncProgress;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _timer.Tick += (_, _) => UpdateStatus();
        Loaded += (_, _) => _timer.Start();
        Unloaded += (_, _) => _timer.Stop();
    }

    public void Refresh()
    {
        _ = LoadAsync();
        UpdateStatus();
    }

    /// <summary>静默同步一次余额 / 点数：只更新卡片 + 记趋势，不弹提示、不抢焦点。</summary>
    private async Task SyncAccountQuietAsync()
    {
        if (_syncingAccount) return;
        _syncingAccount = true;
        try
        {
            var bal = await Session.GetBalanceAsync();
            var pts = await Session.GetPointsAsync();
            if (bal == null && pts == null) return;
            ShowBalancePoints(bal, pts);
        }
        catch (Exception ex) { App.LogError(ex, "MinePage.AutoSync"); }
        finally { _syncingAccount = false; }
    }

    private void UpdateStatus()
    {
        if (_games.Count == 0) _games = LibraryService.LoadAll();

        var (text, kind) = AccountService.DetectStatus(_games);
        StatusText.Text = text;
        StatusDot.Fill = kind switch
        {
            "playing" => new SolidColorBrush(Color.FromRgb(0x59, 0xC4, 0x6A)),
            "online" => new SolidColorBrush(Color.FromRgb(0x3F, 0x7D, 0xF6)),
            _ => new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x96))
        };
        StatusText.Foreground = (Brush)FindResource("TextPrimary");
    }

    private async Task LoadAsync()
    {
        LoadAccounts();

        PersonaText.Text = string.IsNullOrEmpty(SteamContext.PersonaName) ? "未找到账号" : SteamContext.PersonaName;
        FriendCodeText.Text = string.IsNullOrEmpty(SteamContext.FriendCode) ? "—" : SteamContext.FriendCode;

        LoadAvatar(SteamContext.AvatarPath, 176);

        _games = await Task.Run(() => LibraryService.LoadAll());
        _gamesCount = _games.Count;
        _installedCount = _games.Count(x => x.Installed);
        _minutes = _games.Sum(g => g.PlaytimeMinutes);
        BuildStats(-1);
        UpdateStatus();

        var key = App.Settings.Data.ApiKey;

        if (Session.HasCookie) _ = LoadAccountAsync();

        if (string.IsNullOrWhiteSpace(key) || SteamContext.SteamId64 == 0)
        {
            LevelText.Text = "未配置 API Key：等级 / 好友需要 Key 才能读。";
            return;
        }

        try
        {
            var sid = SteamContext.SteamId64;
            var levelJson = await Http.GetStringAsync(
                $"https://api.steampowered.com/IPlayerService/GetSteamLevel/v1/?key={key}&steamid={sid}",
                TimeSpan.FromSeconds(8));
            if (levelJson != null)
            {
                using var doc = JsonDocument.Parse(levelJson);
                if (doc.RootElement.TryGetProperty("response", out var r) &&
                    r.TryGetProperty("player_level", out var lv))
                    LevelText.Text = $"Steam 等级 {lv.GetInt32()}";
            }

            var ownedJson = await Http.GetStringAsync(
                $"https://api.steampowered.com/IPlayerService/GetOwnedGames/v1/?key={key}&steamid={sid}&include_appinfo=1&include_played_free_games=1",
                TimeSpan.FromSeconds(12));
            if (ownedJson != null)
            {
                using var doc = JsonDocument.Parse(ownedJson);
                if (doc.RootElement.TryGetProperty("response", out var r) &&
                    r.TryGetProperty("games", out var games) && games.ValueKind == JsonValueKind.Array)
                {
                    _gamesCount = games.GetArrayLength();
                    long minutes = 0;
                    foreach (var g in games.EnumerateArray())
                        if (g.TryGetProperty("playtime_forever", out var p)) minutes += p.GetInt64();
                    _minutes = minutes;
                    BuildStats(-1);
                }
            }

            await LoadFriendsAsync(key, sid);
        }
        catch
        {
        }
    }

    // ───────── 多账号 ─────────
    private void LoadAccounts()
    {
        AccountPanel.Children.Clear();
        var accounts = AccountService.Load();
        AccountCount.Text = accounts.Count == 0 ? "" : $"{accounts.Count} 个";

        if (accounts.Count == 0)
        {
            AccountPanel.Children.Add(new TextBlock
            {
                Text = "本机没有记住的账号。",
                FontSize = 11.5,
                Foreground = (Brush)FindResource("TextSecondary"),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        foreach (var acc in accounts)
        {
            var row = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = acc.AutoLogin ? (Brush)FindResource("SelectedBg") : Brushes.Transparent,
                Padding = new Thickness(8),
                Margin = new Thickness(0, 2, 0, 2),
                Cursor = Cursors.Hand
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var avatar = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(9),
                Background = (Brush)FindResource("HoverBg"),
                ClipToBounds = true,
                Child = new Image { Stretch = Stretch.UniformToFill }
            };
            if (File.Exists(acc.AvatarPath))
                LoadAvatar(acc.AvatarPath, 68, (Image)avatar.Child);

            var info = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(acc.PersonaName) ? acc.AccountName : acc.PersonaName,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimary"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            info.Children.Add(new TextBlock
            {
                Text = acc.AccountName + (acc.AutoLogin ? "　· 当前" : ""),
                FontSize = 10.5,
                Foreground = acc.AutoLogin ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("TextSecondary"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            Grid.SetColumn(avatar, 0);
            Grid.SetColumn(info, 1);
            grid.Children.Add(avatar);
            grid.Children.Add(info);
            row.Child = grid;

            var captured = acc;
            row.MouseLeftButtonUp += (_, _) => SwitchAccount(captured);
            AccountPanel.Children.Add(row);
        }
    }

    private async void SwitchAccount(SteamAccount acc)
    {
        if (acc.SteamId == SteamContext.SteamId64 && !acc.AutoLogin) { /* 允许重设为自动登录 */ }
        if (acc.AutoLogin && acc.SteamId == SteamContext.SteamId64)
        {
            MessageBox.Show($"{acc.PersonaName} 已经是当前账号了。", "切换账号", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var answer = MessageBox.Show(
            $"切换到「{(string.IsNullOrWhiteSpace(acc.PersonaName) ? acc.AccountName : acc.PersonaName)}」？\n\n" +
            "会先完全退出 Steam，把 loginusers.vdf 里这个账号设为自动登录（改前自动备份），再重新启动 Steam。\n" +
            "如果这个账号没有保存密码，Steam 会要求你手动输入一次。",
            "切换账号", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK) return;

        var (ok, message) = await Task.Run(() => AccountService.Switch(acc.SteamId, true));
        Notifications.Add(ok ? "账号已切换" : "账号切换失败", message, ok ? "ok" : "error");
        if (!ok)
        {
            MessageBox.Show(message, "切换账号", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SteamContext.Reload();
        Refresh();
    }

    private void LoadAvatar(string path, int decodeWidth, Image? target = null)
    {
        if (!File.Exists(path)) return;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path);
            bmp.DecodePixelWidth = decodeWidth;
            bmp.EndInit();
            bmp.Freeze();
            if (target != null) target.Source = bmp;
            else Avatar.Source = bmp;
        }
        catch
        {
            // 头像缓存坏了就不显示
        }
    }

    private int _friendsCount = -1;

    private void BuildStats()
    {
        StatsPanel.Children.Clear();
        StatsPanel.Children.Add(StatCard("游戏数量", _gamesCount.ToString()));
        StatsPanel.Children.Add(StatCard("总时长", _minutes >= 60 ? $"{_minutes / 60.0:F0} 小时" : $"{_minutes} 分钟"));
        StatsPanel.Children.Add(StatCard("已安装", _installedCount.ToString()));
        StatsPanel.Children.Add(StatCard("好友", _friendsCount < 0 ? "—" : _friendsCount.ToString()));
    }

    private void BuildStats(int friends)
    {
        if (friends < 0 && CookieSync.Friends.HasValue) friends = CookieSync.Friends.Value;
        if (friends >= 0) _friendsCount = friends;
        BuildStats();
    }

    private Border StatCard(string title, string value)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["TextSecondary"]
        });
        panel.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = 21,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 6, 0, 0),
            Foreground = (Brush)Application.Current.Resources["TextPrimary"]
        });

        return new Border
        {
            Style = (Style)Application.Current.Resources["StatCard"],
            Margin = new Thickness(0, 0, 8, 0),
            Child = panel
        };
    }

    private async Task LoadFriendsAsync(string key, long sid)
    {
        // 好友列表卡已移除；这里只补「好友数」，避免统计卡一直显示 —
        try
        {
            var url = $"https://api.steampowered.com/ISteamUser/GetFriendList/v1/?key={key}&steamid={sid}&relationship=friend";
            var json = await Http.ProxyGetAsync(url, App.Settings.Data.Cookie ?? "", TimeSpan.FromSeconds(12));
            if (string.IsNullOrWhiteSpace(json)) return;

            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("friendslist", out var fl) &&
                fl.TryGetProperty("friends", out var arr) && arr.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                var count = 0;
                foreach (var _ in arr.EnumerateArray()) count++;
                if (count > 0) BuildStats(count);
            }
        }
        catch
        {
            // 取不到就保持 —
        }
    }

    private static async Task<ImageSource?> LoadImageAsync(string? url)
    {
        if (string.IsNullOrEmpty(url)) return null;
        var bytes = await Http.GetBytesAsync(url, TimeSpan.FromSeconds(6));
        if (bytes == null) return null;
        try
        {
            var bmp = new BitmapImage();
            using var ms = new MemoryStream(bytes);
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.DecodePixelWidth = 56;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>「预估账号总价」卡片：纯代码追加到页面末尾，不动 XAML。</summary>
    /// <summary>找右栏（第 3 列）里装卡片的 StackPanel：就是 ScrollViewer 的内容。</summary>
    /// <summary>找右栏（信息区）装卡片的 StackPanel：取宽度最大的那个 ScrollViewer 的内容。</summary>
    private Panel? FindHost()
    {
        ScrollViewer? best = null;
        foreach (var sv in FindChildren<ScrollViewer>(this))
        {
            if (sv.Content is not Panel p || p.Children.Count == 0) continue;
            if (best == null || sv.ActualWidth > best.ActualWidth) best = sv;
        }
        return best?.Content as Panel;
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
    private void AddValueCard()
    {
        try
        {
            // 页面根是 Grid（左账号列表 + 右信息区），卡片要塞进右栏的滚动面板里
            var host = FindHost();
            if (host == null) return;
            if (host.Children.OfType<Border>().Any(b => (b.Tag as string) == "value-card")) return;

            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = "预估账号总价",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimary")
            });
            panel.Children.Add(new TextBlock
            {
                Text = "把库里每个游戏按当前商店价格累加（价格缓存 3 天）。首次计算约 1–3 分钟。",
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0),
                Foreground = (Brush)FindResource("TextSecondary")
            });

            var value = new TextBlock
            {
                Text = "—",
                FontSize = 21,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 10, 0, 0),
                Foreground = (Brush)FindResource("TextPrimary")
            };
            panel.Children.Add(value);

            var status = new TextBlock
            {
                Text = "",
                FontSize = 11,
                Margin = new Thickness(0, 4, 0, 0),
                Foreground = (Brush)FindResource("TextSecondary")
            };
            panel.Children.Add(status);

            var run = new Button
            {
                Content = "计算估值",
                Style = (Style)FindResource("GhostButton"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 10, 0, 0)
            };
            run.Click += async (_, _) =>
            {
                var ids = LibraryService.LoadAll().Select(g => g.AppId).Distinct().ToList();
                if (ids.Count == 0) { status.Text = "库里没有游戏。"; return; }

                run.IsEnabled = false;
                status.Text = $"正在取价 0/{ids.Count}…";
                try
                {
                    var (total, ok, fail) = await AccountValue.EstimateAsync(ids, (done, all) =>
                        Dispatcher.BeginInvoke(() => status.Text = $"正在取价 {done}/{all}…　已算 ¥{AccountValue.RunningTotal:N2}"));
                    value.Text = "¥ " + total.ToString("N2");
                status.Text = $"全部 {ids.Count} 个游戏（含没装的）里，{ok} 个有价累加，{fail} 个取不到价（免费/下架/接口失败）";
                ValueHistory.Record((int)Math.Round(total * 100), ids.Count);
                var snaps = ValueHistory.All();
                if (snaps.Count >= 2)
                {
                    var delta = snaps[^1].Cents - snaps[0].Cents;
                    status.Text += $"\n总价趋势：{snaps.Count} 次记录，从 ¥{snaps[0].Cents / 100.0:F2} 到 ¥{snaps[^1].Cents / 100.0:F2}（{(delta >= 0 ? "+" : "")}{delta / 100.0:F2}）";
                    panel.Children.Insert(panel.Children.IndexOf(run), MiniChart.Build(snaps.Select(s => (s.At, s.Cents)).ToList(), 372, 92));
                }
                }
                catch (Exception ex)
                {
                    status.Text = "计算失败：" + ex.Message;
                }
                finally
                {
                    run.IsEnabled = true;
                }
            };
            panel.Children.Add(run);

            var card = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = (Brush)FindResource("CardBg"),
                BorderBrush = (Brush)FindResource("BorderSoft"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16),
                Margin = new Thickness(0, 12, 0, 0),
                Tag = "value-card",
                Child = panel
            };
            host.Children.Add(card);
        }
        catch (Exception ex)
        {
            App.LogError(ex, "MinePage.AddValueCard");
        }
    }
    private Border? _syncBar;
    private ProgressBar? _syncProgress;

    /// <summary>「我的」页底部的同步进度条（圆角、主题色），同步结束自动隐藏。</summary>
    private void ShowSyncBar(int done, int total, string label)
    {
        try
        {
            if (_syncBar == null && Content is Grid root)
            {
                _syncProgress = new ProgressBar
                {
                    Height = 6,
                    Minimum = 0,
                    Maximum = 100,
                    BorderThickness = new Thickness(0),
                    Background = (Brush)FindResource("HoverBg"),
                    Foreground = (Brush)FindResource("AccentBrush")
                };

                var text = new TextBlock
                {
                    Text = label,
                    FontSize = 10.5,
                    Margin = new Thickness(0, 4, 0, 0),
                    Foreground = (Brush)FindResource("TextSecondary")
                };
                TextBlock? _ = text;

                var inner = new StackPanel();
                inner.Children.Add(_syncProgress);
                inner.Children.Add(text);

                _syncBar = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Background = (Brush)FindResource("CardBg"),
                    BorderBrush = (Brush)FindResource("BorderSoft"),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 0, 14, 6),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    IsHitTestVisible = false,
                    Visibility = Visibility.Collapsed,
                    Child = inner,
                    Tag = "sync-bar"
                };
                Grid.SetColumn(_syncBar, 2);
                Grid.SetColumnSpan(_syncBar, 1);
                root.Children.Add(_syncBar);
            }

            if (_syncBar == null || _syncProgress == null) return;
            var percent = total > 0 ? done * 100.0 / total : 0;
            _syncProgress.Value = percent;
            if (_syncBar.Child is StackPanel sp && sp.Children.Count > 1 && sp.Children[1] is TextBlock tb)
                tb.Text = done >= total ? "同步完成" : $"同步中 {done}/{total}：{label}…";
            _syncBar.Visibility = Visibility.Visible;

            if (done >= total)
            {
                var bar = _syncBar;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
                timer.Tick += (_, _) => { timer.Stop(); if (bar != null) bar.Visibility = Visibility.Collapsed; };
                timer.Start();
            }
        }
        catch (Exception ex)
        {
            App.LogError(ex, "MinePage.ShowSyncBar");
        }
    }

    private void OnSyncProgress(int done, int total, string label)
    {
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var percent = total > 0 ? done * 100 / total : 0;
                // 账户提示句已随余额/点数一起移除，这里只更新进度条
                _ = percent;
                ShowSyncBar(done, total, label);
            }
            catch { }
        });
    }
    private async void SyncCookie_Click(object sender, RoutedEventArgs e)
    {
        if (!Session.HasCookie)
        {
            Toast.Show("还没保存 Cookie，先点「登录并抓取 Cookie」。", "warn");
            return;
        }

        App.Note("同步登录态 / 余额与点数");
        if (AccountSpinner != null) AccountSpinner.IsActive = true;   // 转圈：正在读余额 / 点数

        // 不阻塞界面：同步与余额/点数都在后台跑，完成后弹一条提示
        _ = Task.Run(async () =>
        {
            try
            {
                await CookieSync.RunAsync();
                var bal = await Session.GetBalanceAsync();
                var pts = await Session.GetPointsAsync();
                await Dispatcher.BeginInvoke(() =>
                {
                    ShowBalancePoints(bal, pts);
                    Refresh();
                });
            }
            catch { }
        });
        return;

        // 余额/点数：先不恢复卡片，同步完用提示条报出来，确认真实数字
        try
        {
            var bal = await Session.GetBalanceAsync();
            var pts = await Session.GetPointsAsync();
            Toast.Show($"余额 {(string.IsNullOrWhiteSpace(bal) ? "—" : bal)}　点数 {(string.IsNullOrWhiteSpace(pts) ? "—" : pts)}", "ok", 6000);
        }
        catch { }
        Refresh();
    }
    private void Activate_Click(object sender, RoutedEventArgs e)
    {
        var win = new ActivationWindow { Owner = Window.GetWindow(this) };
        win.ShowDialog();
    }

    private void LoginCookie_Click(object sender, RoutedEventArgs e)
    {
        if (!CookieLogin.ShowAndSave(Window.GetWindow(this))) return;
        _ = LoadAccountAsync();
    }

    private async Task LoadAccountAsync()
    {
        try
        {

        }
        catch
        {
        }
    }

    private void CopyCode_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(SteamContext.FriendCode)) return;
        try
        {
            Clipboard.SetText(SteamContext.FriendCode);
            CopyCode.Content = "已复制";
        }
        catch
        {
            CopyCode.Content = "复制失败";
        }
    }

    private TextBlock? _balanceLine;

    /// <summary>在「账户（登录态）」卡里补一行余额/点数；只为显示，不参与布局计算。</summary>
    private void ShowBalancePoints(string? balance, string? points)
    {
        try
        {
            // 卡片里已有具名控件（BalanceValue / PointsValue），优先写它们，写完直接返回
            BalanceValue.Text = string.IsNullOrWhiteSpace(balance) ? "—" : balance;
            PointsValue.Text = string.IsNullOrWhiteSpace(points) ? "—" : points;

            // 顺手记一条到统计趋势里（同一天多次只更新当天那条，不会把曲线撑爆）
            try
            {
                double? bal = null;
                if (!string.IsNullOrWhiteSpace(balance))
                {
                    var digits = balance!.Replace("¥", "").Replace("￥", "").Replace(",", "").Trim();
                    if (double.TryParse(digits, out var b)) bal = Math.Round(b, 2);
                }

                int? pts = null;
                if (!string.IsNullOrWhiteSpace(points) && int.TryParse(points!.Replace(",", ""), out var p)) pts = p;

                if (bal != null || pts != null) StatsStore.SampleAccount(bal, pts, null);
            }
            catch { }

            Toast.Show($"余额 {BalanceValue.Text}　点数 {PointsValue.Text}",
                (string.IsNullOrWhiteSpace(balance) && string.IsNullOrWhiteSpace(points)) ? "warn" : "ok", 5000);
            return;

            if (_balanceLine == null)
            {
                _balanceLine = new TextBlock
                {
                    FontSize = 15,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 8, 0, 0),
                    Foreground = (Brush)FindResource("TextPrimary"),
                    Tag = "balance-line"
                };
                var anchor = FindName("AccountCardPanel") as Panel;
                if (anchor != null) anchor.Children.Add(_balanceLine);
                else
                {
                    var host = this.Content as Panel;
                    host?.Children.Add(_balanceLine);
                }
            }

            _balanceLine.Text = $"Steam 余额 {(string.IsNullOrWhiteSpace(balance) ? "—" : balance)}　·　Steam 点数 {(string.IsNullOrWhiteSpace(points) ? "—" : points)}";

            // 卡片里那一行可能落在不可见的位置（页面根是 Grid），所以同时用提示条报一次，保证看得见
            Toast.Show(_balanceLine.Text, (string.IsNullOrWhiteSpace(balance) && string.IsNullOrWhiteSpace(points)) ? "warn" : "ok", 6000);
        }
        catch { }
    }

    /// <summary>把静默浏览器显示出来，让用户在里面登录 Steam；登录后再同步就能读到余额/点数。</summary>
    private async void OpenPointsLogin_Click(object sender, RoutedEventArgs e)
    {
        var ok = await Headless.ShowForLogin("https://store.steampowered.com/points/shop/?l=schinese");
        Toast.Show(ok ? "已打开内部浏览器：请在里面登录 Steam，看到昵称后再点「同步登录态数据」。"
                      : "内部浏览器起不来，详见 logs\\headless.log。", ok ? "ok" : "error", 8000);
    }
}
