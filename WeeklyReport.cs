using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SteamHelper;

/// <summary>
/// 周报图片：最近 7 天玩了什么、新增多少小时、解锁多少成就、愿望单有没有史低。
/// 复用分享图的画法（Grid + RenderTargetBitmap），输出到 reports 目录并用默认程序打开。
/// </summary>
public static class WeeklyReport
{
    private static string Dir
    {
        get
        {
            var dir = Path.Combine(AppPaths.Root, "reports");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string? Generate(List<GameEntry> games, List<long> hidden)
    {
        try
        {
            const int w = 1080;
            const int h = 1350;

            var accent = (Color)ColorConverter.ConvertFromString(
                (App.Settings.Data.Accent is { Length: > 0 } a ? a : "#3F7DF6"));

            var bg = new LinearGradientBrush(
                ThemeManager.Blend(accent, Colors.Black, 0.45),
                ThemeManager.Blend(accent, Colors.Black, 0.9), 90);

            var root = new Grid { Width = w, Height = h, Background = bg };
            var stack = new StackPanel { Margin = new Thickness(64, 56, 64, 48) };

            var week = $"{DateTime.Now.AddDays(-6):MM-dd} ~ {DateTime.Now:MM-dd}";
            stack.Children.Add(new TextBlock
            {
                Text = "本周游戏小结",
                FontSize = 44,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White
            });
            stack.Children.Add(new TextBlock
            {
                Text = week + "　·　SteamHelper",
                FontSize = 18,
                Foreground = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)),
                Margin = new Thickness(0, 8, 0, 0)
            });

            // 三条大数字
            var gains = PlaytimeHistory.RecentGains(7);
            var addedMinutes = gains.Sum(x => x.Item2);
            var perfect = games.Count(g => AchievementStore.IsPerfect(g.AppId));
            var untouched = games.Count(g => g.PlaytimeMinutes <= 0);

            var stats = new UniformGrid { Columns = 3, Margin = new Thickness(0, 34, 0, 0) };
            void Stat(string title, string value)
            {
                var card = new Border
                {
                    CornerRadius = new CornerRadius(16),
                    Background = new SolidColorBrush(Color.FromArgb(38, 255, 255, 255)),
                    Padding = new Thickness(18, 16, 18, 16),
                    Margin = new Thickness(0, 0, 12, 0)
                };
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock
                {
                    Text = title,
                    FontSize = 15,
                    Foreground = new SolidColorBrush(Color.FromArgb(190, 255, 255, 255))
                });
                sp.Children.Add(new TextBlock
                {
                    Text = value,
                    FontSize = 34,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                    Margin = new Thickness(0, 8, 0, 0)
                });
                card.Child = sp;
                stats.Children.Add(card);
            }

            Stat("本周新增", addedMinutes >= 60 ? $"{addedMinutes / 60.0:F0} 小时" : $"{addedMinutes} 分钟");
            Stat("已通关", perfect + " 个");
            Stat("还没开始", untouched + " 个");
            stack.Children.Add(stats);

            // Top 5
            stack.Children.Add(new TextBlock
            {
                Text = "本周玩得最多",
                FontSize = 24,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                Margin = new Thickness(0, 40, 0, 16)
            });

            if (gains.Count == 0)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = PlaytimeHistory.DaysRecorded() < 2
                        ? "还差几天数据：程序每天记一次游玩时长，连续用两天后这里就会有内容。"
                        : "最近 7 天没有新增游玩时长。",
                    FontSize = 16,
                    Foreground = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            else
            {
                var byId = games.ToDictionary(g => g.AppId, g => g);
                var rank = 1;
                foreach (var (appId, minutes) in gains.Take(5))
                {
                    var name = byId.TryGetValue(appId, out var g) ? g.Name : "AppID " + appId;
                    var row = new Grid { Margin = new Thickness(0, 0, 0, 12) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var index = new TextBlock
                    {
                        Text = rank + ".",
                        FontSize = 20,
                        Foreground = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)),
                        Width = 44
                    };
                    row.Children.Add(index);

                    var title = new TextBlock
                    {
                        Text = name,
                        FontSize = 19,
                        Foreground = Brushes.White,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    Grid.SetColumn(title, 1);
                    row.Children.Add(title);

                    var time = new TextBlock
                    {
                        Text = minutes >= 60 ? $"{minutes / 60.0:F1} 小时" : minutes + " 分钟",
                        FontSize = 17,
                        Foreground = new SolidColorBrush(Color.FromArgb(210, 255, 255, 255))
                    };
                    Grid.SetColumn(time, 2);
                    row.Children.Add(time);

                    stack.Children.Add(row);
                    rank++;
                }
            }

            // 愿望单史低提示：「史低」必须跟**今天之前**的历史比，否则只要有记录就恒成立
            var wishDrops = new List<string>();
            foreach (var item in Watchlist.All.Take(30))
            {
                var low = PriceHistory.LowestCentsBeforeToday(item.AppId);
                var last = PriceHistory.LastCents(item.AppId);
                if (low > 0 && last > 0 && last < low)
                    wishDrops.Add($"{item.Name} ¥{last / 100.0:F2}");
            }
            if (wishDrops.Count > 0)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "愿望单里正在史低",
                    FontSize = 24,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White,
                    Margin = new Thickness(0, 34, 0, 12)
                });
                stack.Children.Add(new TextBlock
                {
                    Text = string.Join("　·　", wishDrops.Take(5)),
                    FontSize = 16,
                    Foreground = new SolidColorBrush(Color.FromArgb(210, 255, 255, 255)),
                    TextWrapping = TextWrapping.Wrap
                });
            }

            stack.Children.Add(new TextBlock
            {
                Text = "由 SteamHelper 生成　·　" + DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)),
                Margin = new Thickness(0, 40, 0, 0)
            });

            root.Children.Add(stack);
            root.Measure(new Size(w, h));
            root.Arrange(new Rect(0, 0, w, h));
            root.UpdateLayout();

            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            bmp.Freeze();

            var path = Path.Combine(Dir, $"weekly-{DateTime.Now:yyyyMMdd-HHmm}.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = File.Create(path)) encoder.Save(fs);

            return path;
        }
        catch (Exception ex)
        {
            App.LogError(ex, "WeeklyReport.Generate");
            return null;
        }
    }
}
