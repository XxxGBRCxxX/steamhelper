using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>
/// 封面缺失时的占位：用游戏名首字母画一个大字，垫在图片下面。
/// 图片一到位就会把字盖住，所以不用来回切换可见性。
/// </summary>
public static class CoverLetter
{
    /// <summary>取名字里第一个有效字符（跳过空格与符号），中文取第一个汉字。</summary>
    public static string InitialOf(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        foreach (var ch in name.Trim())
        {
            if (char.IsLetterOrDigit(ch)) return ch.ToString().ToUpperInvariant();
        }
        return "?";
    }

    /// <summary>造一个居中的大字块，作为封面的底。</summary>
    public static TextBlock Create(string? name, double fontSize = 30)
    {
        var text = new TextBlock
        {
            Text = InitialOf(name),
            FontSize = fontSize,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        return text;
    }

    /// <summary>把「字母底线 + 图片」叠进一个 Grid，直接塞给封面 Border。</summary>
    public static Grid Wrap(Image image, string? name, double fontSize = 30)
    {
        var grid = new Grid();
        grid.Children.Add(Create(name, fontSize));
        grid.Children.Add(image);
        return grid;
    }
}
