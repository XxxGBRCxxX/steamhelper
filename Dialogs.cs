using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace SteamHelper;

public class DialogBase : Window
{
    protected readonly StackPanel Body;

    protected DialogBase(string title, double width = 640, double height = 700, bool scroll = true)
    {
        Width = width;
        Height = height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;

        Body = new StackPanel { Margin = new Thickness(0, 8, 8, 0) };

        var header = new Grid { Height = 44 };
        header.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"],
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0)
        });

        var close = new Button
        {
            Content = "✕",
            Width = 30,
            Height = 28,
            HorizontalAlignment = HorizontalAlignment.Right,
            Style = (Style)Application.Current.Resources["IconButton"],
            Foreground = (Brush)Application.Current.Resources["TextSecondary"]
        };
        close.Click += (_, _) => Close();
        header.Children.Add(close);

        var layout = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);

        if (scroll)
        {
            layout.Children.Add(new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = Body,
                Margin = new Thickness(0, 0, -6, 0)
            });
        }
        else layout.Children.Add(Body);

        Content = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources["BorderSoft"],
            Background = (Brush)Application.Current.Resources["DialogBg"],
            Padding = new Thickness(18, 10, 18, 16),
            Child = layout
        };

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { /* 拖动被打断 */ }
            }
        };
    }

    protected TextBlock Text(string text, double size = 12.5, bool bold = false, Brush? brush = null, double top = 0)
        => new()
        {
            Text = text,
            FontSize = size,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = brush ?? (Brush)Application.Current.Resources["TextPrimary"],
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, top, 0, 0)
        };

    protected TextBlock Muted(string text, double top = 0)
        => Text(text, 11.5, false, (Brush)Application.Current.Resources["TextSecondary"], top);

    protected Border Block(UIElement child)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = (Brush)Application.Current.Resources["HoverBg"],
            Padding = new Thickness(12),
            Margin = new Thickness(0, 8, 0, 0),
            Child = child
        };
        return b;
    }

    protected Button Ghost(string text, Action click, double width = 0)
    {
        var b = new Button { Content = text, Style = (Style)Application.Current.Resources["GhostButton"], Margin = new Thickness(0, 0, 8, 0) };
        if (width > 0) b.Width = width;
        b.Click += (_, _) => click();
        return b;
    }

    protected Button Primary(string text, Action click, double width = 0)
    {
        var b = new Button { Content = text, Style = (Style)Application.Current.Resources["PrimaryButton"], Margin = new Thickness(0, 0, 8, 0) };
        if (width > 0) b.Width = width;
        b.Click += (_, _) => click();
        return b;
    }
}

public class LaunchWindow : DialogBase
{
    public LaunchWindow(GameEntry game) : base("启动 " + game.Name, 560, 420, false)
    {
        var cover = new Border
        {
            CornerRadius = new CornerRadius(10),
            Height = 180,
            ClipToBounds = true,
            Background = (Brush)Application.Current.Resources["HoverBg"],
            Child = new Image { Source = game.Cover, Stretch = Stretch.UniformToFill }
        };
        Body.Children.Add(cover);
        Body.Children.Add(Text(game.Name, 17, true, null, 12));
        Body.Children.Add(Muted($"{game.PlaytimeText} · {game.SizeText} · {game.LastPlayedText}", 4));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(Primary("通过 Steam 启动", () =>
        {
            SteamContext.LaunchGame(game.AppId);
            Close();
        }));
        buttons.Children.Add(Ghost("直接启动", () =>
        {
            var exe = LibraryService.FindExecutable(game);
            if (exe == null)
            {
                MessageBox.Show("没找到可执行文件，这个游戏可能必须由 Steam 启动。", "直接启动");
                return;
            }
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exe,
                    WorkingDirectory = Path.GetDirectoryName(exe)!,
                    UseShellExecute = true
                });
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show("启动失败：" + ex.Message, "直接启动");
            }
        }));
        Body.Children.Add(buttons);

        Body.Children.Add(Muted("直接启动会跳过 Steam 的 DRM 检查，很多游戏会闪退或提示未登录；能进的是少数。", 14));
    }
}

public class EditGameWindow : DialogBase
{
    public EditGameWindow(GameEntry game) : base("修改游戏信息", 560, 420, false)
    {
        var nameBox = new TextBox
        {
            Text = game.Name,
            Height = 34,
            Margin = new Thickness(0, 6, 0, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["SearchBox"]
        };
        Body.Children.Add(Text("显示名称", 12, true));
        Body.Children.Add(nameBox);

        Body.Children.Add(Text("封面图片", 12, true, null, 14));
        var coverPath = App.Settings.Data.Covers.TryGetValue(game.AppId.ToString(), out var c) ? c : "";
        var pathBox = new TextBox
        {
            Text = coverPath,
            Height = 34,
            Margin = new Thickness(0, 6, 0, 0),
            IsReadOnly = true,
            VerticalContentAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["SearchBox"]
        };
        Body.Children.Add(pathBox);

        var browse = Ghost("选择图片…", () =>
        {
            var dlg = new OpenFileDialog { Filter = "图片|*.png;*.jpg;*.jpeg;*.webp" };
            if (dlg.ShowDialog() == true)
            {
                var target = Path.Combine(AppPaths.CacheDir, $"cover-{game.AppId}{Path.GetExtension(dlg.FileName)}");
                AppPaths.Ensure();
                File.Copy(dlg.FileName, target, true);
                pathBox.Text = target;
            }
        });
        browse.Margin = new Thickness(0, 8, 0, 0);
        Body.Children.Add(browse);

        var save = Primary("保存", () =>
        {
            var newName = nameBox.Text.Trim();
            if (string.IsNullOrEmpty(newName)) newName = game.Name;
            App.Settings.Data.Renamed[game.AppId.ToString()] = newName;
            if (!string.IsNullOrEmpty(pathBox.Text))
                App.Settings.Data.Covers[game.AppId.ToString()] = pathBox.Text;
            App.Settings.Save();
            DialogResult = true;
            Close();
        });
        save.Margin = new Thickness(0, 18, 0, 0);
        Body.Children.Add(save);

        Body.Children.Add(Muted("只改本程序的显示，不动 Steam 库里真正的名字与封面图。", 12));
    }
}

public class FakeWindow : DialogBase
{
    private readonly StackPanel _list = new();

    public FakeWindow() : base("假入库", 720, 560)
    {
        Body.Children.Add(Muted("这里只做「本地条目」：给自己还没买、或者想记下来的游戏建个卡片，能看封面、能跳商店页。它不会出现在 Steam 库里，也不会伪造许可证——那需要 hook Steam 客户端，属于绕过授权，不做。"));
        Body.Children.Add(_list);

        var appBox = new TextBox { Height = 32, Width = 120, Margin = new Thickness(0, 0, 8, 0), Style = (Style)Application.Current.Resources["SearchBox"], Tag = "AppID" };
        var nameBox = new TextBox { Height = 32, Width = 180, Margin = new Thickness(0, 0, 8, 0), Style = (Style)Application.Current.Resources["SearchBox"], Tag = "名称（可留空自动取）" };

        var addRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        addRow.Children.Add(appBox);
        addRow.Children.Add(nameBox);
        addRow.Children.Add(Primary("添加", () => _ = AddByAppIdAsync(appBox.Text, nameBox.Text)));
        Body.Children.Add(addRow);

        var importRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        importRow.Children.Add(Ghost("从 .lua 导入…", ImportLua));
        importRow.Children.Add(Ghost("清空全部", () =>
        {
            if (App.Settings.Data.FakeGames.Count == 0) return;
            if (MessageBox.Show("清空所有假入库条目？", "假入库", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            App.Settings.Data.FakeGames.Clear();
            App.Settings.Save();
            Render();
        }));
        Body.Children.Add(importRow);

        Body.Children.Add(Muted("导入只读取 AppID 和清单号做索引，不写任何 Steam 目录、不生成可被内核工具消费的脚本。", 10));

        Render();
    }

    private async Task AddByAppIdAsync(string idText, string nameText)
    {
        if (!long.TryParse(idText.Trim(), out var id) || id <= 0)
        {
            MessageBox.Show("AppID 得是数字。");
            return;
        }
        if (App.Settings.Data.FakeGames.Any(f => f.AppId == id))
        {
            MessageBox.Show("这个 AppID 已经在列表里了。");
            return;
        }

        var name = nameText.Trim();
        if (string.IsNullOrEmpty(name))
        {
            var d = await StoreService.GetAsync(id);
            name = d.Loaded && !string.IsNullOrWhiteSpace(d.Name) ? d.Name : "AppID " + id;
        }

        App.Settings.Data.FakeGames.Add(new FakeGame { AppId = id, Name = name });
        App.Settings.Save();
        Notifications.Add("假入库 +1", $"{name}（AppID {id}）已加入本地假入库列表。", "info");
        Render();
    }

    private void ImportLua()
    {
        var dlg = new OpenFileDialog { Filter = "Lua 清单|*.lua|所有文件|*.*", Multiselect = true };
        if (dlg.ShowDialog() != true) return;

        int added = 0, skipped = 0;
        foreach (var file in dlg.FileNames)
        {
            foreach (var (appId, manifest) in LuaManifest.Parse(file))
            {
                if (App.Settings.Data.FakeGames.Any(f => f.AppId == appId)) { skipped++; continue; }
                App.Settings.Data.FakeGames.Add(new FakeGame
                {
                    AppId = appId,
                    Name = "AppID " + appId,
                    Manifest = manifest
                });
                added++;
            }
        }

        App.Settings.Save();
        Render();
        Notifications.Add("假入库导入", $"从 {dlg.FileNames.Length} 个 lua 里识别出 {added} 个新条目，跳过重复 {skipped} 个。", "info");
        MessageBox.Show($"新增 {added} 个，跳过重复 {skipped} 个。\n名称会在打开列表时按商店接口补全（取不到就保留 AppID）。", "导入完成");
        _ = FillNamesAsync();
    }

    private async Task FillNamesAsync()
    {
        foreach (var f in App.Settings.Data.FakeGames.ToList())
        {
            if (!f.Name.StartsWith("AppID ")) continue;
            var d = await StoreService.GetAsync(f.AppId);
            if (d.Loaded && !string.IsNullOrWhiteSpace(d.Name)) f.Name = d.Name;
        }
        App.Settings.Save();
        Render();
    }

    private void Render()
    {
        _list.Children.Clear();
        if (App.Settings.Data.FakeGames.Count == 0)
        {
            _list.Children.Add(Muted("还没有假入库条目。", 10));
            return;
        }

        foreach (var f in App.Settings.Data.FakeGames.ToList())
        {
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cover = new Border
            {
                Width = 50,
                Height = 50,
                CornerRadius = new CornerRadius(8),
                Background = (Brush)Application.Current.Resources["HoverBg"],
                ClipToBounds = true,
                Child = new Image { Source = CoverLoader.Load(f.AppId), Stretch = Stretch.UniformToFill }
            };
            Grid.SetColumn(cover, 0);
            row.Children.Add(cover);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            info.Children.Add(Text(f.Name, 13, true));
            info.Children.Add(Muted($"AppID {f.AppId}" + (string.IsNullOrEmpty(f.Manifest) ? "" : $"　清单 {f.Manifest}")));
            Grid.SetColumn(info, 1);
            row.Children.Add(info);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            buttons.Children.Add(Ghost("商店页", () => SteamContext.LaunchStore(f.AppId)));
            buttons.Children.Add(Ghost("删除", () =>
            {
                App.Settings.Data.FakeGames.RemoveAll(x => x.AppId == f.AppId);
                App.Settings.Save();
                Render();
            }));
            Grid.SetColumn(buttons, 2);
            row.Children.Add(buttons);

            _list.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = (Brush)Application.Current.Resources["HoverBg"],
                Padding = new Thickness(10),
                Margin = new Thickness(0, 3, 0, 3),
                Child = row
            });
        }
    }
}

/// <summary>只读解析 OpenSteamTool 风格的 lua：addappid(id) / setManifestid(id, "gid")。</summary>
public static class LuaManifest
{
    public static IEnumerable<(long appId, string manifest)> Parse(string path)
    {
        string text;
        try { text = File.ReadAllText(path); }
        catch { yield break; }

        var manifests = new Dictionary<long, string>();
        foreach (System.Text.RegularExpressions.Match m in
                 System.Text.RegularExpressions.Regex.Matches(text, @"setManifestid\s*\(\s*(\d+)\s*,\s*""(\d+)"""))
        {
            if (long.TryParse(m.Groups[1].Value, out var id)) manifests[id] = m.Groups[2].Value;
        }

        foreach (System.Text.RegularExpressions.Match m in
                 System.Text.RegularExpressions.Regex.Matches(text, @"addappid\s*\(\s*(\d+)"))
        {
            if (!long.TryParse(m.Groups[1].Value, out var id) || id <= 0) continue;
            yield return (id, manifests.TryGetValue(id, out var gid) ? gid : "");
        }
    }
}

public class SettingsWindow : DialogBase
{
    public SettingsWindow() : base("设置", 600, 660)
    {
        var s = App.Settings.Data;

        Body.Children.Add(Text("主题模式", 12.5, true));
        var mode = new ComboBox { Height = 32, Margin = new Thickness(0, 6, 0, 0), Width = 200, HorizontalAlignment = HorizontalAlignment.Left };
        mode.Items.Add("跟随系统");
        mode.Items.Add("浅色");
        mode.Items.Add("深色");
        mode.SelectedIndex = s.ThemeMode switch { "Light" => 1, "Dark" => 2, _ => 0 };
        Body.Children.Add(mode);

        Body.Children.Add(Text("主题色", 12.5, true, null, 14));
        var accent = new TextBox
        {
            Text = s.Accent,
            Width = 140,
            Height = 32,
            Margin = new Thickness(0, 6, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Style = (Style)Application.Current.Resources["SearchBox"]
        };
        Body.Children.Add(accent);
        Body.Children.Add(PresetRow(accent, new[] { "#3F7DF6", "#7C5CFF", "#00A884", "#E5534B", "#F0A020", "#E45FA0" }));

        Body.Children.Add(Text("背景色（留空跟随主题）", 12.5, true, null, 14));
        var bg = new TextBox
        {
            Text = s.Background,
            Width = 140,
            Height = 32,
            Margin = new Thickness(0, 6, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Style = (Style)Application.Current.Resources["SearchBox"]
        };
        Body.Children.Add(bg);
        Body.Children.Add(PresetRow(bg, new[] { "", "#0F1115", "#161A21", "#1E1B2E", "#F6F6FA", "#111820" }));

        var acrylic = new CheckBox
        {
            Content = "半透明毛玻璃背景",
            IsChecked = s.Acrylic,
            Margin = new Thickness(0, 16, 0, 0),
            Foreground = (Brush)Application.Current.Resources["TextPrimary"]
        };
        Body.Children.Add(acrylic);

        Body.Children.Add(Text("Steam Web API Key", 12.5, true, null, 16));
        var key = new TextBox
        {
            Text = s.ApiKey,
            Height = 32,
            Margin = new Thickness(0, 6, 0, 0),
            Style = (Style)Application.Current.Resources["SearchBox"]
        };
        Body.Children.Add(key);
        Body.Children.Add(Muted("在 https://steamcommunity.com/dev/apikey 免费申请。填了才能读到等级、好友、全部已购游戏；不填就用本地数据。Key 只存在本机 settings.json，别外传。"));

        var save = Primary("保存", () =>
        {
            s.ThemeMode = mode.SelectedIndex switch { 1 => "Light", 2 => "Dark", _ => "System" };
            s.Accent = string.IsNullOrWhiteSpace(accent.Text) ? "#3F7DF6" : accent.Text.Trim();
            s.Background = bg.Text.Trim();
            s.Acrylic = acrylic.IsChecked == true;
            s.ApiKey = key.Text.Trim();
            App.Settings.Save();
            ThemeManager.Apply(s);
            DialogResult = true;
            Close();
        });
        save.Margin = new Thickness(0, 20, 0, 0);
        Body.Children.Add(save);
    }

    private StackPanel PresetRow(TextBox target, string[] colors)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var c in colors)
        {
            var brush = c == ""
                ? (Brush)Application.Current.Resources["HoverBg"]
                : new SolidColorBrush(ThemeManager.ParseColor(c, Colors.Gray));

            var swatch = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(0, 0, 8, 0),
                Background = brush,
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)Application.Current.Resources["BorderSoft"],
                Cursor = Cursors.Hand,
                ToolTip = c == "" ? "跟随主题" : c
            };
            swatch.MouseLeftButtonUp += (_, _) => target.Text = c;
            row.Children.Add(swatch);
        }
        return row;
    }
}
