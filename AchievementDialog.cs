using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>
/// 修改成就（9.7.0）。
///
/// 入口从「侧边栏一个成就页」改成「库里右键某个游戏 → 修改成就」：
/// 成就天然属于某一个游戏，页面里再放一个选游戏的下拉框纯属多余，
/// 而且很容易把「给哪个游戏改的」看错 —— 上一个版本就是这么误操作的风险。
///
/// 原理不变：借游戏自带的 steam_api64.dll 走 ISteamUserStats（与 SAM 同一条路）。
/// 窗口顶部固定一条提醒，因为「先退游戏、别关 Steam」是成功率最高的两件事。
/// </summary>
public class AchievementDialog : Window
{
    private readonly GameEntry _game;
    private readonly StackPanel _rows = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _summary = new();
    private readonly Button _unlockAll;
    private readonly Button _refresh;
    private readonly Border _listBorder;
    private List<SteamStats.AchievementInfo> _items = new();
    private bool _busy;
    private readonly string? _shotPath;

    public AchievementDialog(GameEntry game, string? shotPath = null)
    {
        _game = game;
        _shotPath = shotPath;
        Title = "修改成就 - " + game.Name;
        Width = 560;
        Height = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Res("AppBg");
        FontFamily = new FontFamily("Microsoft YaHei UI");

        var root = new Grid { Margin = new Thickness(18, 14, 18, 14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 标题
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        head.Children.Add(new TextBlock
        {
            Text = game.Name,
            FontSize = 19,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        _summary.Text = "appid " + game.AppId + (game.Installed ? "" : " · 本机没装");
        _summary.FontSize = 11.5;
        _summary.Foreground = Res("TextSecondary");
        _summary.Margin = new Thickness(0, 3, 0, 0);
        head.Children.Add(_summary);
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        // 提醒条（固定在顶部，不因为滚动看不见）
        var tip = new Border
        {
            Background = Res("AccentSoft"),
            BorderBrush = Res("BorderSoft"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 10)
        };
        tip.Child = new TextBlock
        {
            Text = "先退出游戏再改：有些游戏退出时会把成就写回自己的存档。改完由 Steam 自己上传，期间别关 Steam。" +
                   "读不到多半是没装这个游戏 —— dll 要从它的安装目录借。",
            FontSize = 11.5,
            Foreground = Res("TextPrimary"),
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetRow(tip, 1);
        root.Children.Add(tip);

        // 列表
        _listBorder = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = Res("CardBg"),
            BorderBrush = Res("BorderSoft"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8)
        };
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        scroll.Content = _rows;
        _listBorder.Child = scroll;
        Grid.SetRow(_listBorder, 2);
        root.Children.Add(_listBorder);

        // 底部按钮
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        _refresh = MakeButton("刷新", false);
        _refresh.Click += (_, _) => ReadAchievements();
        _unlockAll = MakeButton("全部解锁", true);
        _unlockAll.Click += (_, _) => UnlockAll();
        var close = MakeButton("关闭", false);
        close.Click += (_, _) => Close();

        _status.FontSize = 11.5;
        _status.Foreground = Res("TextSecondary");
        _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(0, 6, 0, 0);

        bottom.Children.Add(_refresh);
        bottom.Children.Add(_unlockAll);
        bottom.Children.Add(close);
        var bottomWrap = new StackPanel();
        bottomWrap.Children.Add(bottom);
        bottomWrap.Children.Add(_status);
        Grid.SetRow(bottomWrap, 3);
        root.Children.Add(bottomWrap);

        Content = root;
        Loaded += (_, _) =>
        {
            ReadAchievements();
            if (_shotPath != null) _ = ShotSelfAsync(_shotPath);
        };
    }

    /// <summary>只给排查用：--shot-ach 把本窗口渲染成 PNG 再自己关掉。</summary>
    private async Task ShotSelfAsync(string path)
    {
        await Task.Delay(2600);
        try
        {
            var w = (int)Math.Ceiling(ActualWidth);
            var h = (int)Math.Ceiling(ActualHeight);
            if (w <= 0 || h <= 0) { Close(); return; }
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(this);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using (var fs = System.IO.File.Create(path)) enc.Save(fs);
        }
        catch { }
        finally { Close(); }
    }

    private void ReadAchievements()
    {
        if (_busy) return;
        _busy = true;
        _refresh.IsEnabled = false;
        _unlockAll.IsEnabled = false;
        _status.Text = "正在通过 Steam 接口读取成就…";
        _rows.Children.Clear();

        var appId = _game.AppId;
        Task.Run(() => SteamStats.Read(appId)).ContinueWith(t =>
        {
            Dispatcher.Invoke(() =>
            {
                _busy = false;
                _refresh.IsEnabled = true;
                var r = t.Result;
                _items = r.Items;
                _status.Text = r.Message;
                if (!r.Ok) return;

                var unlocked = r.Items.Count(a => a.Achieved);
                _summary.Text = "appid " + appId + " · " + r.Items.Count + " 个成就，已解锁 " +
                                unlocked + " 个，未解锁 " + (r.Items.Count - unlocked) + " 个";
                _unlockAll.IsEnabled = r.Items.Any(a => !a.Achieved);

                foreach (var a in r.Items.OrderBy(a => a.Achieved).ThenBy(a => a.Name))
                {
                    _rows.Children.Add(new Border
                    {
                        CornerRadius = new CornerRadius(8),
                        Background = a.Achieved ? Res("HoverBg") : Brushes.Transparent,
                        Padding = new Thickness(10, 6, 10, 6),
                        Margin = new Thickness(0, 0, 0, 3),
                        Child = new StackPanel
                        {
                            Children =
                            {
                                new TextBlock
                                {
                                    Text = a.Name,
                                    FontSize = 12,
                                    FontWeight = FontWeights.SemiBold,
                                    Foreground = Res("TextPrimary"),
                                    TextWrapping = TextWrapping.Wrap
                                },
                                new TextBlock
                                {
                                    Text = a.StateText,
                                    FontSize = 11,
                                    Foreground = a.Achieved ? Res("TextPrimary") : Res("TextSecondary")
                                }
                            }
                        }
                    });
                }
            });
        });
    }

    private void UnlockAll()
    {
        var pending = _items.Where(a => !a.Achieved).Select(a => a.Name).ToList();
        if (pending.Count == 0) { _status.Text = "都已经解锁了。"; return; }
        if (MessageBox.Show(
                "把「" + _game.Name + "」剩下的 " + pending.Count + " 个成就全部解锁？\n\n" +
                "· 先退出游戏再点，有些游戏退出时会把成就写回去；\n" +
                "· 解锁会真的提交到你的账号，提交过的成就收不回来。",
                "全部解锁", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;

        _unlockAll.IsEnabled = false;
        _status.Text = "正在写入…";
        var appId = _game.AppId;
        Task.Run(() => SteamStats.UnlockAll(appId, pending)).ContinueWith(t =>
        {
            Dispatcher.Invoke(() =>
            {
                _status.Text = t.Result.Message;
                ReadAchievements();
            });
        });
    }

    private static Brush Res(string key) =>
        Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;

    private Button MakeButton(string text, bool primary)
    {
        return new Button
        {
            Content = text,
            FontSize = 12,
            Height = 30,
            MinWidth = 92,
            Margin = new Thickness(0, 0, 8, 0),
            Style = Application.Current.TryFindResource(primary ? "PrimaryButton" : "GhostButton") as Style
        };
    }
}
