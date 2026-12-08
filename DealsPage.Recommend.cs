using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>「推荐」模式的附加能力：换一批、按自定义标签筛选（放在 partial 里，避免动主文件的大段逻辑）。</summary>
public partial class DealsPage
{
    private int _recommendOffset;    // 「换一批」的轮转偏移
    private string _customTags = ""; // 自定义标签（逗号分隔，空则不筛）

    /// <summary>按自定义标签过滤推荐；标签取自本地标签缓存。</summary>
    private List<DealItem> FilterByCustomTags(List<DealItem> src)
    {
        if (_customTags.Length == 0) return src;

        var wanted = _customTags
            .Split(new[] { ',', '，', '、', ' ', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim())
            .Where(x => x.Length > 0)
            .ToList();

        if (wanted.Count == 0) return src;

        return src.Where(d =>
        {
            var tags = StoreService.GetCachedTags(d.AppId);
            return tags.Any(t => wanted.Any(w => t.Contains(w, StringComparison.OrdinalIgnoreCase)));
        }).ToList();
    }

    /// <summary>造「换一批 + 自定义标签」这一行（由调用方放到标签下方，独立成行）。</summary>
    private FrameworkElement? BuildRecommendTools()
    {
        try
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 8, 0, 0),
                Tag = "deal-recommend-tools"
            };

            var reshuffle = new Button
            {
                Content = "换一批",
                Style = (Style)FindResource("GhostButton"),
                Height = 30,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(0, 0, 8, 0)
            };
            reshuffle.Click += (_, _) =>
            {
                _recommendOffset += 20;      // 往后挪一批，到头自动绕回（取模在 Render 里做）
                if (!_recommendMode)
                {
                    Toast.Show("请先切到「推荐」再换一批", "warn", 4000);
                    return;
                }
                Render();
            };

            var tagBox = new TextBox
            {
                Width = 220,
                Height = 30,
                VerticalContentAlignment = VerticalAlignment.Center,
                Style = (Style)FindResource("SearchBox"),
                Tag = "自选标签（逗号分隔，如 动作,开放世界）",
                ToolTip = "只按这些标签筛推荐；留空则用你库里玩得最久的标签"
            };
            tagBox.KeyDown += (_, e) =>
            {
                if (e.Key != System.Windows.Input.Key.Enter) return;
                _ = ApplyCustomTagsAsync(tagBox.Text);
            };

            var apply = new Button
            {
                Content = "按标签筛",
                Style = (Style)FindResource("GhostButton"),
                Height = 30,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(8, 0, 0, 0)
            };
            apply.Click += async (_, _) => await ApplyCustomTagsAsync(tagBox.Text);

            var clear = new Button
            {
                Content = "清除",
                Style = (Style)FindResource("GhostButton"),
                Height = 30,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(8, 0, 0, 0)
            };
            clear.Click += (_, _) =>
            {
                tagBox.Text = "";
                _ = ApplyCustomTagsAsync("");
            };

            var hideOwned = new CheckBox
            {
                Content = "隐藏已拥有",
                IsChecked = App.Settings.Data.DealsHideOwned,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0)
            };
            hideOwned.Checked += (_, _) => { App.Settings.Data.DealsHideOwned = true; App.Settings.Save(); Render(); };
            hideOwned.Unchecked += (_, _) => { App.Settings.Data.DealsHideOwned = false; App.Settings.Save(); Render(); };

            var wishPrice = new Button
            {
                Content = "刷新愿望单价格",
                Style = (Style)FindResource("GhostButton"),
                Height = 30,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(0, 0, 8, 0),
                ToolTip = "把「收藏」里的游戏价格记一次，跌破历史最低的会进通知"
            };
            wishPrice.Click += async (_, _) =>
            {
                try
                {
                    Toast.Show("正在刷新愿望单价格…", "info", 3000);
                    var (recorded, lows, alerts) = await PriceHistory.RefreshWishlistAsync();
                    var msg = $"记录了 {recorded} 个价格" + (lows > 0 ? $"，其中 {lows} 个创新低" : "");
                    if (alerts.Count > 0)
                        MessageBox.Show(msg + Environment.NewLine + Environment.NewLine + "降幅达标的：" + Environment.NewLine +
                                        string.Join(Environment.NewLine, alerts), "愿望单降价提醒");
                    else Toast.Show(msg, "ok", 6000);
                }
                catch (Exception ex) { Toast.Show("刷新失败：" + ex.Message, "error", 6000); }
            };

            row.Children.Add(reshuffle);
            row.Children.Add(wishPrice);
            row.Children.Add(hideOwned);
            row.Children.Add(tagBox);
            row.Children.Add(apply);
            row.Children.Add(clear);
            return row;
        }
        catch (Exception ex)
        {
            App.LogError(ex, "DealsPage.BuildRecommendTools");
            return null;
        }
    }

    private void ApplyCustomTagsDirect(string? text)
    {
        _customTags = (text ?? "").Trim();
        _recommendOffset = 0;

        if (!_recommendMode)
        {
            Toast.Show("已记下标签；切到「推荐」就会按它筛", "ok", 4000);
            return;
        }

        Render();
        Toast.Show(_customTags.Length == 0 ? "已清除标签筛选" : "已按标签筛选：" + _customTags, "ok", 4000);
    }
}
