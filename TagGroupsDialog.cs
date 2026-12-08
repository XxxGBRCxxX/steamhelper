using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>
/// 标签合并规则编辑器：一行一条「组名 = 标签1,标签2,…」。
/// 例如「动作 = 动作,动作冒险,砍杀」——自动整理时这些标签都会归到「动作」。
/// </summary>
public static class TagGroupsDialog
{
    public static bool Show(Window? owner)
    {
        var win = new Window
        {
            Title = "标签合并规则",
            Width = 720,
            Height = 560,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            Background = (Brush)Application.Current.Resources["AppBg"],
            ResizeMode = ResizeMode.CanResize
        };

        var root = new StackPanel { Margin = new Thickness(18) };

        root.Children.Add(new TextBlock
        {
            Text = "一行一条：组名 = 标签1,标签2,…",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"]
        });

        root.Children.Add(new TextBlock
        {
            Text = "左边是你希望看到的收藏夹名，右边是 Steam 社区标签（逗号分隔，中英文逗号都行）。\n" +
                   "自动整理时这些标签都会归到左边那个名字，于是「动作」「动作冒险」就合成一个「动作」。\n" +
                   "留空则不做任何合并。改完点「保存」。",
            Style = (Style)Application.Current.Resources["SubText"],
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 10)
        });

        var box = new TextBox
        {
            AcceptsReturn = true,
            AcceptsTab = false,
            Height = 330,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12.5,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = (Brush)Application.Current.Resources["AppBg"],
            Foreground = (Brush)Application.Current.Resources["TextPrimary"],
            TextWrapping = TextWrapping.NoWrap,
            Text = Render(TagGroups.Load())
        };
        root.Children.Add(box);

        var hint = new TextBlock
        {
            Style = (Style)Application.Current.Resources["SubText"],
            Margin = new Thickness(0, 6, 0, 0)
        };
        root.Children.Add(hint);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };

        var reset = new Button
        {
            Content = "恢复默认",
            Style = (Style)Application.Current.Resources["GhostButton"],
            Margin = new Thickness(0, 0, 8, 0)
        };
        reset.Click += (_, _) =>
        {
            try
            {
                System.IO.File.Delete(System.IO.Path.Combine(AppPaths.Root, "tag-groups.json"));
                TagGroups.Reload();
                box.Text = Render(TagGroups.Load());
                hint.Text = "已恢复默认规则（点保存才生效）。";
            }
            catch { }
        };

        var cancel = new Button
        {
            Content = "取消",
            Style = (Style)Application.Current.Resources["GhostButton"],
            Margin = new Thickness(0, 0, 8, 0)
        };
        cancel.Click += (_, _) => win.Close();

        var save = new Button
        {
            Content = "保存",
            Style = (Style)Application.Current.Resources["PrimaryButton"]
        };
        save.Click += (_, _) =>
        {
            var groups = Parse(box.Text);
            TagGroups.Save(groups);
            TagGroups.Reload();
            win.DialogResult = true;
            win.Close();
        };

        buttons.Children.Add(reset);
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        root.Children.Add(buttons);

        win.Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        return win.ShowDialog() == true;
    }

    private static string Render(List<TagGroups.Group> groups)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var g in groups)
        {
            if (string.IsNullOrWhiteSpace(g.Name)) continue;
            sb.Append(g.Name).Append(" = ").Append(string.Join(",", g.Tags)).AppendLine();
        }
        return sb.ToString();
    }

    private static List<TagGroups.Group> Parse(string text)
    {
        var list = new List<TagGroups.Group>();
        foreach (var raw in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;

            var idx = line.IndexOf('=');
            if (idx <= 0) continue;

            var name = line[..idx].Trim();
            var tags = line[(idx + 1)..].Split(new[] { ',', '，', '、', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => t.Trim())
                .Where(t => t.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (name.Length == 0 || tags.Count == 0) continue;
            list.Add(new TagGroups.Group { Name = name, Tags = tags });
        }
        return list;
    }
}
