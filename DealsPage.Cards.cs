using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>购买页卡片的角标与价格补齐（把「已有」放封面上，价格缺失时异步补）。</summary>
public partial class DealsPage
{
    /// <summary>把封面外面再包一层 Grid，右上角叠「已有」角标；没有就不包。</summary>
    private FrameworkElement WithOwnedBadge(UIElement cover, long appId)
    {
        if (!OwnedIds.Contains(appId)) return (FrameworkElement)cover;

        var grid = new Grid();
        grid.Children.Add(cover);

        var badge = new Border
        {
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Color.FromArgb(210, 24, 28, 38)),
            Padding = new Thickness(6, 2, 6, 2),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 8, 0),
            Child = new TextBlock
            {
                Text = "已拥有",
                FontSize = 10,
                Foreground = new SolidColorBrush(Color.FromRgb(0x7F, 0xB6, 0xFF))
            }
        };
        badge.IsHitTestVisible = false;
        grid.Children.Add(badge);
        return grid;
    }

    /// <summary>原价：加删除线。</summary>
    private static TextBlock StruckPrice(string original)
    {
        var tb = new TextBlock
        {
            FontSize = 11,
            Margin = new Thickness(8, 2, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)Application.Current.Resources["TextSecondary"]
        };
        tb.Inlines.Add(new Run(original)
        {
            TextDecorations = TextDecorations.Strikethrough
        });
        return tb;
    }

    /// <summary>价格缺失（商店列表没给）时，用商店详情补一次；补到就更新这一行。</summary>
    private async Task FillPriceAsync(DealItem d, TextBlock priceText, TextBlock? subText)
    {
        try
        {
            var info = await StoreService.GetAsync(d.AppId);
            if (info == null) return;

            if (!string.IsNullOrWhiteSpace(info.Price) && (d.Final == "—" || string.IsNullOrWhiteSpace(d.Final)))
            {
                d.Final = info.Price;
                if (priceText != null) priceText.Text = d.Final;
            }

            if (subText != null && string.IsNullOrWhiteSpace(subText.Text))
            {
                var detail = info.Developers;
                if (!string.IsNullOrWhiteSpace(detail)) subText.Text = detail;
            }
        }
        catch { }
    }
}
