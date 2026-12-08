using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;

namespace SteamHelper;

public class DetailsWindow : DialogBase
{
    private readonly GameEntry _game;
    private readonly StackPanel _dynamic = new();

    public DetailsWindow(GameEntry game) : base(game.Name, 720, 760)
    {
        _game = game;

        var cover = new Border
        {
            CornerRadius = new CornerRadius(10),
            Height = 200,
            ClipToBounds = true,
            Background = (Brush)Application.Current.Resources["HoverBg"],
            Child = new Image { Source = game.Cover, Stretch = Stretch.UniformToFill }
        };
        Body.Children.Add(cover);

        Body.Children.Add(Text(game.Name, 18, true, null, 12));
        var local = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        local.Children.Add(Muted($"AppID {game.AppId}　·　{game.PlaytimeText}　·　{game.SizeText}"));
        Body.Children.Add(local);

        Body.Children.Add(_dynamic);
        Body.Children.Add(Text("所在收藏", 12, true, null, 14));
        Body.Children.Add(Muted(CollectionsOf(game.AppId), 3));
        Body.Children.Add(Text("安装位置", 12, true, null, 14));
        Body.Children.Add(Muted(string.IsNullOrEmpty(game.Path) ? "未安装" : game.Path, 3));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(Primary("打开商店页", () => SteamContext.LaunchStore(game.AppId)));
        buttons.Children.Add(Ghost("打开文件夹", () => SteamContext.OpenFolder(game.Path)));
        Body.Children.Add(buttons);

        Loaded += async (_, _) => await LoadAsync();
    }

    /// <summary>这个游戏在哪些收藏夹里（Steam 自带与智能筛选没有静态成员，不会列出来）。</summary>
    private static string CollectionsOf(long appId)
    {
        try
        {
            var file = CollectionsService.Load();
            var names = file.Collections.Values
                .Where(c => c.Added.Contains(appId))
                .Select(c => c.Name)
                .ToList();
            return names.Count == 0 ? "这个游戏不在任何收藏夹里。" : string.Join("、", names);
        }
        catch
        {
            return "收藏信息读不到。";
        }
    }

    private async Task LoadAsync()
    {
        _dynamic.Children.Clear();
        _dynamic.Children.Add(Muted("正在取商店信息…", 10));

        var d = await StoreService.GetAsync(_game.AppId);
        _dynamic.Children.Clear();

        if (!d.Loaded)
        {
            _dynamic.Children.Add(Muted("商店信息取不到（直连被挡、本机也没有可用的代理）。库里的本地信息仍然可用。", 10));
            return;
        }

        if (!string.IsNullOrEmpty(d.Price))
        {
            _dynamic.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = (Brush)Application.Current.Resources["AccentSoft"],
                Padding = new Thickness(10, 5, 10, 5),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 10, 0, 0),
                Child = Text(d.Price, 12.5, true, (Brush)Application.Current.Resources["AccentBrush"])
            });
        }

        _dynamic.Children.Add(Row("开发商", d.Developers));
        _dynamic.Children.Add(Row("发行商", d.Publishers));
        _dynamic.Children.Add(Row("发行日期", d.ReleaseDate));
        _dynamic.Children.Add(Row("类型", d.Genres));
        _dynamic.Children.Add(Row("分类", d.Categories));

        if (!string.IsNullOrEmpty(d.DetailedDescription))
        {
            _dynamic.Children.Add(Text("简介", 12, true, null, 14));
            var box = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = (Brush)Application.Current.Resources["HoverBg"],
                Padding = new Thickness(12),
                Margin = new Thickness(0, 6, 0, 0),
                Child = new TextBlock
                {
                    Text = d.DetailedDescription.Length > 1200 ? d.DetailedDescription[..1200] + "…" : d.DetailedDescription,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12,
                    LineHeight = 19,
                    Foreground = (Brush)Application.Current.Resources["TextSecondary"]
                }
            };
            _dynamic.Children.Add(box);
        }
    }

    private Grid Row(string label, string value)
    {
        var g = new Grid { Margin = new Thickness(0, 5, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = Muted(label);
        Grid.SetColumn(l, 0);
        g.Children.Add(l);
        var v = Text(string.IsNullOrWhiteSpace(value) ? "—" : value, 12);
        Grid.SetColumn(v, 1);
        g.Children.Add(v);
        return g;
    }
}

public class ShareWindow : DialogBase
{
    private readonly GameEntry _game;
    private readonly Image _preview = new() { Stretch = Stretch.Uniform, Height = 300 };
    private bool _vertical;
    private bool _light;

    public ShareWindow(GameEntry game) : base("生成分享图", 720, 720)
    {
        _game = game;

        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        var h = new RadioButton { Style = (Style)Application.Current.Resources["SubTab"], Content = "横屏 16:9", IsChecked = true, GroupName = "share" };
        var v = new RadioButton { Style = (Style)Application.Current.Resources["SubTab"], Content = "竖屏 9:16", GroupName = "share" };
        h.Checked += (_, _) => { _vertical = false; UpdatePreview(); };
        v.Checked += (_, _) => { _vertical = true; UpdatePreview(); };
        tabs.Children.Add(h);
        tabs.Children.Add(v);
        Body.Children.Add(tabs);
        var themes = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        themes.Children.Add(new TextBlock
        {
            Text = "配色：",
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            Foreground = (Brush)Application.Current.Resources["TextSecondary"]
        });
        var darkBtn = new RadioButton { Style = (Style)Application.Current.Resources["SubTab"], Content = "深色", IsChecked = true, GroupName = "sharetheme" };
        var lightBtn = new RadioButton { Style = (Style)Application.Current.Resources["SubTab"], Content = "浅色", GroupName = "sharetheme" };
        darkBtn.Checked += (_, _) => { _light = false; UpdatePreview(); };
        lightBtn.Checked += (_, _) => { _light = true; UpdatePreview(); };
        themes.Children.Add(darkBtn);
        themes.Children.Add(lightBtn);
        Body.Children.Add(themes);

        var frame = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = (Brush)Application.Current.Resources["HoverBg"],
            Padding = new Thickness(8),
            Child = _preview
        };
        Body.Children.Add(frame);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(Primary("复制到剪贴板", Copy));
        buttons.Children.Add(Ghost("另存为 PNG", Save));
        Body.Children.Add(buttons);

        Body.Children.Add(Muted("图里带商店二维码；价格 / 简介 / 标签来自 Steam 商店接口，取不到时会留空而不是乱写。", 10));
        Loaded += async (_, _) => await LoadAsync();
    }

    private AppDetails? _details;

    private async Task LoadAsync()
    {
        _details = await StoreService.GetAsync(_game.AppId);
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        var bmp = Render();
        _preview.Source = bmp;
    }

    private RenderTargetBitmap? _last;

    /// <summary>把「单人、Steam 成就、DUALSHOCK 控制器支持」这种串整理成短标签串（丢掉纯功能性噪音）。</summary>
    private static string CleanTags(string raw, int maxItems = 6)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var parts = raw.Split(new[] { '、', ',', '，', '/' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .Where(p => !p.Contains("DUALSHOCK", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains("DualSense", StringComparison.OrdinalIgnoreCase)
                     && !p.StartsWith("#category_", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains("自定义音量", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains("无需应对快速反应", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains("字幕", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains("远程同乐", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains("远程畅玩", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains("Steam 云", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains("集换式卡牌", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains("排名", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains("统计数据", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains("可选颜色", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains("随时保存", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains("立体声", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains("环绕声", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains("HDR", StringComparison.OrdinalIgnoreCase))
            .Take(maxItems)
            .ToList();
        return string.Join(" · ", parts);
    }

    /// <summary>给整张图加圆角：渲染完再按圆角矩形裁一次，直接输出就是圆角 PNG。</summary>
    private static RenderTargetBitmap Round(RenderTargetBitmap src, double radius)
    {
        try
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var rect = new Rect(0, 0, src.Width, src.Height);
                dc.PushClip(new RectangleGeometry(rect, radius, radius));
                dc.DrawImage(src, rect);
                dc.Pop();
            }
            var outBmp = new RenderTargetBitmap(src.PixelWidth, src.PixelHeight, 96, 96, PixelFormats.Pbgra32);
            outBmp.Render(dv);
            outBmp.Freeze();
            return outBmp;
        }
        catch
        {
            return src;
        }
    }

    private RenderTargetBitmap Render()
    {
        int w = _vertical ? 720 : 1280;
        int h = _vertical ? 1280 : 720;
        var d = _details;

        var accent = (Color)ColorConverter.ConvertFromString(
            (App.Settings.Data.Accent is { Length: > 0 } a ? a : "#3F7DF6"));

        var bg = _light
            ? new LinearGradientBrush(Colors.White, ThemeManager.Blend(accent, Colors.White, 0.84), 90)
            : new LinearGradientBrush(ThemeManager.Blend(accent, Colors.Black, 0.42), ThemeManager.Blend(accent, Colors.Black, 0.88), 90);

        Brush fg = _light ? new SolidColorBrush(Color.FromRgb(0x12, 0x16, 0x1E)) : Brushes.White;
        Brush fg2 = _light ? new SolidColorBrush(Color.FromRgb(0x3A, 0x42, 0x4E)) : new SolidColorBrush(Color.FromArgb(215, 255, 255, 255));
        Brush fg3 = _light ? new SolidColorBrush(Color.FromRgb(0x55, 0x5E, 0x6C)) : new SolidColorBrush(Color.FromArgb(180, 255, 255, 255));
        Brush fg4 = _light ? new SolidColorBrush(Color.FromRgb(0x77, 0x80, 0x8E)) : new SolidColorBrush(Color.FromArgb(150, 255, 255, 255));

        var root = new Grid { Width = w, Height = h, Background = bg };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(_vertical ? 520 : 340) });   // 封面
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });    // 正文
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                          // 页脚

        // ── ① 封面：铺满 + 底部渐变压暗，名字叠在图上（比原来"上图下字"更紧凑） ──
        var hero = new Grid();
        var coverImage = new Image
        {
            Source = _game.Cover ?? CoverLoader.Load(_game.AppId),
            Stretch = Stretch.UniformToFill
        };
        RenderOptions.SetBitmapScalingMode(coverImage, BitmapScalingMode.HighQuality);
        hero.Children.Add(coverImage);

        // 没有封面时至少有个首字母，不至于一片空白
        if (coverImage.Source == null)
        {
            hero.Children.Add(new TextBlock
            {
                Text = CoverLetter.InitialOf(_game.Name),
                FontSize = _vertical ? 180 : 140,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        var scrim = new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Height = _vertical ? 300 : 220
        };
        scrim.Background = new LinearGradientBrush(
            Color.FromArgb(0, 0, 0, 0), Color.FromArgb(215, 0, 0, 0), 90);
        hero.Children.Add(scrim);

        var heroText = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(48, 0, 48, 26)
        };
        heroText.Children.Add(new TextBlock
        {
            Text = _game.Name,
            FontSize = _vertical ? 44 : 40,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = _vertical ? 130 : 108
        });
        heroText.Children.Add(new TextBlock
        {
            Text = d?.Loaded == true
                ? $"{d.Price}　·　{d.Developers}　·　{d.ReleaseDate}"
                : _game.PlaytimeText,
            FontSize = 17,
            Foreground = new SolidColorBrush(Color.FromArgb(225, 255, 255, 255)),
            Margin = new Thickness(0, 8, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 48
        });
        hero.Children.Add(heroText);

        var heroClip = new Border
        {
            CornerRadius = new CornerRadius(20),
            ClipToBounds = true,
            Margin = new Thickness(34, 28, 34, 0),
            Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)),
            Child = hero
        };
        Grid.SetRow(heroClip, 0);
        root.Children.Add(heroClip);

        // ── ② 正文：标签做成小胶囊（自动换行），下面是简介（限制行数） ──
        var body = new StackPanel { Margin = new Thickness(48, 22, 48, 0) };

        var chips = new WrapPanel();
        void Chip(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            chips.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(9),
                Background = _light ? new SolidColorBrush(Color.FromArgb(28, 0, 0, 0))
                                    : new SolidColorBrush(Color.FromArgb(38, 255, 255, 255)),
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(0, 0, 7, 7),
                Child = new TextBlock { Text = text, FontSize = 13.5, Foreground = fg2 }
            });
        }

        if (d?.Loaded == true)
        {
            foreach (var t in CleanTags(d.Genres).Split('、', StringSplitOptions.RemoveEmptyEntries).Take(4)) Chip(t);
            foreach (var t in StoreService.GetCachedTags(_game.AppId).Take(6)) Chip(t);
        }
        if (chips.Children.Count > 0) body.Children.Add(chips);

        var desc = string.IsNullOrWhiteSpace(d?.ShortDescription) ? "" : d!.ShortDescription;
        if (desc.Length > 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = desc,
                FontSize = 15,
                LineHeight = 24,
                Foreground = fg4,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = _vertical ? 150 : 78,
                Margin = new Thickness(0, chips.Children.Count > 0 ? 12 : 4, 0, 0)
            });
        }
        else
        {
            body.Children.Add(new TextBlock
            {
                Text = "SteamHelper 生成 · 点右下二维码打开商店页",
                FontSize = 15,
                Foreground = fg4,
                Margin = new Thickness(0, 6, 0, 0)
            });
        }

        Grid.SetRow(body, 1);
        root.Children.Add(body);

        // ── ③ 页脚：左侧品牌与时长，右侧二维码 ──
        var footer = new Grid { Margin = new Thickness(48, 0, 48, 34) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var footerText = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        footerText.Children.Add(new TextBlock
        {
            Text = "SteamHelper",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = fg3
        });
        footerText.Children.Add(new TextBlock
        {
            Text = _game.PlaytimeText + (d?.Loaded == true && !string.IsNullOrWhiteSpace(d.Developers) ? "　·　" + d.Developers : ""),
            FontSize = 12,
            Foreground = fg4,
            Margin = new Thickness(0, 4, 0, 0)
        });
        footer.Children.Add(footerText);

        var qr = MakeQr(d?.StoreUrl ?? $"https://store.steampowered.com/app/{_game.AppId}");
        if (qr != null)
        {
            var qrBorder = new Border
            {
                Width = _vertical ? 150 : 112,
                Height = _vertical ? 150 : 112,
                CornerRadius = new CornerRadius(12),
                Background = Brushes.White,
                Padding = new Thickness(6),
                Child = new Image { Source = qr, Stretch = Stretch.Uniform }
            };
            Grid.SetColumn(qrBorder, 1);
            footer.Children.Add(qrBorder);
        }

        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        root.Measure(new Size(w, h));
        root.Arrange(new Rect(0, 0, w, h));
        root.UpdateLayout();

        var flat = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        flat.Render(root);
        flat.Freeze();

        var bmp = Round(flat, 28);
        _last = bmp;
        return bmp;
    }
    private static ImageSource? MakeQr(string url)
    {
        try
        {
            using var gen = new QRCodeGenerator();
            var data = gen.CreateQrCode(url, QRCodeGenerator.ECCLevel.Q);
            var png = new PngByteQRCode(data).GetGraphic(6);
            var bmp = new BitmapImage();
            using var ms = new MemoryStream(png);
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private void Copy()
    {
        if (_last == null) return;
        try
        {
            Clipboard.SetImage(_last);
            MessageBox.Show("已复制到剪贴板，直接粘贴到聊天窗口就行。", "分享图");
        }
        catch (Exception ex)
        {
            MessageBox.Show("复制失败：" + ex.Message, "分享图");
        }
    }

    private void Save()
    {
        if (_last == null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "PNG|*.png",
            FileName = $"steam-{_game.AppId}-{DateTime.Now:HHmmss}.png"
        };
        if (dlg.ShowDialog() != true) return;
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(_last));
        using var fs = File.Create(dlg.FileName);
        enc.Save(fs);
        MessageBox.Show("已保存：" + dlg.FileName, "分享图");
    }
}
