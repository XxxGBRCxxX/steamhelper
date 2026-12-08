using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SteamHelper.Inv;

namespace SteamHelper;

/// <summary>
/// 库存总览（9.5.0）。
///
/// 与「库」页的分工：库页负责「单个游戏」——收藏夹、标签、成就、挂卡、启动；
/// 这一页负责「整个库存」——一共多少、装了多少、占多少盘、这一周玩了什么、自上次以来变了什么。
///
/// 数据全部来自已经存在的通道，没有新增联网接口：
///  · 游戏与时长：LibraryService.LoadAll()（appmanifest + localconfig + 已购缓存）
///  · 已购全量：社区游戏页 / IPlayerService（与库页同一条，可手动刷新）
///  · 两周时长：Inv.RecentPlay（官方 GetRecentlyPlayedGames）
///  · 库文件夹：Inv.LibraryFolders（libraryfolders.vdf + DriveInfo）
///  · 变化：Inv.InventorySnapshotStore（本机快照对比）
/// </summary>
public class InventoryPage : UserControl, IRefreshable
{
    private readonly TextBlock _status = new();
    private readonly StackPanel _cards = new();
    private readonly StackPanel _folders = new();
    private readonly StackPanel _recent = new();
    private readonly StackPanel _changes = new();
    private readonly StackPanel _doctor = new();
    private readonly TextBlock _recentNote = new();
    private readonly TextBlock _changeNote = new();
    private bool _busy;

    public InventoryPage()
    {
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var root = new StackPanel { Margin = new Thickness(0, 4, 10, 0), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };

        root.Children.Add(new TextBlock
        {
            Text = "库存总览",
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary")
        });
        root.Children.Add(new TextBlock
        {
            Text = "把「本机已装」与「账号已购」合成一张总账：总量、占用、这两周玩了什么、自上次查看以来变了什么。" +
                   "数字全部来自本地 appmanifest 与官方接口，拿不到的地方会写「未配置」，不会拿 0 冒充。",
            FontSize = 11.5,
            Foreground = Res("TextSecondary"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0)
        });

        // ── 操作 ──
        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var btnRefresh = MakeButton("刷新库存", true);
        btnRefresh.Click += async (_, _) => await SyncAsync(pullOwned: true);
        actions.Children.Add(btnRefresh);

        var btnRescan = MakeButton("只重扫本机", false);
        btnRescan.Click += async (_, _) => await SyncAsync(pullOwned: false);
        actions.Children.Add(btnRescan);

        var btnBaseline = MakeButton("记为基线", false);
        btnBaseline.ToolTip = "把当前状态存成对比基线，下次打开就能看到「新增 / 卸载 / 时长变化」";
        btnBaseline.Click += (_, _) =>
        {
            var games = LibraryService.LoadAll();
            InventorySnapshotStore.Save(InventorySnapshotStore.FromGames(games));
            Toast.Show($"已记为基线（{games.Count} 个游戏）", "ok");
            RenderChanges(games);
            RenderDoctor(games);
        };
        actions.Children.Add(btnBaseline);

        var btnDoctor = MakeButton("检查完整性", false);
        btnDoctor.ToolTip = "查重复安装 / 目录缺失 / 时长读不到；只报告，不自动删除任何东西";
        btnDoctor.Click += (_, _) => RenderDoctor(LibraryService.LoadAll());
        actions.Children.Add(btnDoctor);

        var btnExport = MakeButton("导出 CSV", false);
        btnExport.Click += (_, _) => ExportCsv();
        actions.Children.Add(btnExport);

        var btnFolder = MakeButton("打开 Steam 目录", false);
        btnFolder.Click += (_, _) => { if (!string.IsNullOrEmpty(SteamContext.SteamPath)) Shell.Open(SteamContext.SteamPath); };
        actions.Children.Add(btnFolder);

        root.Children.Add(actions);

        _status.FontSize = 11.5;
        _status.Foreground = Res("TextSecondary");
        _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(2, 10, 0, 0);
        root.Children.Add(_status);

        root.Children.Add(Card("概览", _cards));
        root.Children.Add(Card("库文件夹", _folders));
        root.Children.Add(Card("最近两周", _recent, _recentNote));
        root.Children.Add(Card("库存变化", _changes, _changeNote));
        root.Children.Add(Card("完整性检查", _doctor));

        scroll.Content = root;
        Content = scroll;

        Loaded += async (_, _) =>
        {
            if (_cards.Children.Count > 0) return;
            await SyncAsync(pullOwned: false);
        };
    }

    public void Refresh()
    {
        if (_busy) return;
        // 配置了 Key 或 Cookie 就顺手把已购与两周时长拉一次（否则看到的永远是上一次的落盘结果）；
        // 什么都没配就只重扫本机，并在「最近两周」卡里说清缺什么。
        var configured = !string.IsNullOrWhiteSpace(App.Settings.Data.ApiKey) || Session.HasCookie;
        _ = SyncAsync(pullOwned: configured);
    }

    // ── 数据 ──────────────────────────────────────────────────────────────

    private async Task SyncAsync(bool pullOwned)
    {
        if (_busy) return;
        _busy = true;
        _status.Text = pullOwned ? "正在同步已购与两周时长…" : "正在重扫本机库…";

        try
        {
            if (pullOwned)
            {
                try
                {
                    SteamContext.Reload();
                    var owned = await Session.GetGamesListAsync();
                    if (owned.Count > 0)
                    {
                        LibraryService.RememberOwned(owned);
                    }
                    else
                    {
                        var ids = await Session.GetOwnedViaApiAsync();
                        if (ids.Count > 0)
                            LibraryService.RememberOwned(ids.Select(id => (id, "AppID " + id, 0)));
                    }
                }
                catch (Exception ex)
                {
                    _status.Text = "已购同步失败：" + ex.Message;
                }

                try
                {
                    var (cache, reason) = await RecentPlay.FetchAsync();
                    if (cache != null) RenderRecent(cache, "已更新");
                    else _recentNote.Text = reason;
                }
                catch (Exception ex)
                {
                    _recentNote.Text = "两周时长获取失败：" + ex.Message;
                }
            }
            else
            {
                // 先把上次的两周数据画出来，避免整页空白
                var cached = RecentPlay.LoadCache();
                if (cached != null) RenderRecent(cached, "缓存");
                else _recentNote.Text = "还没有两周数据。" + (Session.HasCookie || !string.IsNullOrWhiteSpace(App.Settings.Data.ApiKey)
                    ? "点「刷新库存」拉一次。"
                    : "最近两周需要 Web API Key 或登录 Cookie（设置 → Steam），现在只能统计本机库。");
            }

            LibraryService.Invalidate();
            var games = await Task.Run(() => LibraryService.LoadAll());
            RenderStats(games);
            RenderFolders(games);
            RenderChanges(games);
            _status.Text = $"完成 · {DateTime.Now:HH:mm:ss} · 共 {games.Count} 个游戏（已装 {games.Count(g => g.Installed)} 个）";
        }
        catch (Exception ex)
        {
            _status.Text = "读取失败：" + ex.Message;
        }
        finally
        {
            _busy = false;
        }
    }

    private void RenderStats(List<GameEntry> games)
    {
        _cards.Children.Clear();

        var installed = games.Where(g => g.Installed).ToList();
        var totalMinutes = games.Sum(g => (long)Math.Max(0, g.PlaytimeMinutes));
        var installedBytes = installed.Sum(g => Math.Max(0, g.SizeOnDisk));
        var folders = LibraryFolders.Scan(games);

        var grid = new WrapPanel();
        grid.Children.Add(Stat("游戏总数", games.Count.ToString(), "含已购未安装"));
        grid.Children.Add(Stat("已安装", installed.Count.ToString(), "本机 appmanifest"));
        grid.Children.Add(Stat("未安装", (games.Count - installed.Count).ToString(),
            string.IsNullOrWhiteSpace(App.Settings.Data.ApiKey) ? "填 API Key 后才完整" : "来自已购清单"));
        grid.Children.Add(Stat("总时长", Format.Duration(TimeSpan.FromMinutes(totalMinutes)), "所有来源取大"));
        grid.Children.Add(Stat("库占用", Format.Bytes(installedBytes), $"{folders.Count} 个库文件夹"));

        var avg = installed.Count == 0 ? 0 : installedBytes / installed.Count;
        grid.Children.Add(Stat("平均单款", Format.Bytes(avg), "按已安装算"));

        _cards.Children.Add(grid);
    }

    private void RenderFolders(List<GameEntry> games)
    {
        _folders.Children.Clear();
        var folders = LibraryFolders.Scan(games);
        if (folders.Count == 0)
        {
            _folders.Children.Add(Hint("没找到 Steam 库目录（Steam 未安装，或 libraryfolders.vdf 不可读）"));
            return;
        }

        foreach (var f in folders)
        {
            var row = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel();
            left.Children.Add(new TextBlock
            {
                Text = f.IsPrimary ? $"主库 · {f.Path}" : (string.IsNullOrWhiteSpace(f.Label) ? f.Path : $"{f.Label} · {f.Path}"),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Res("TextPrimary"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var sub = $"{f.GameCount} 个游戏 · 占用 {Format.Bytes(f.GameBytes)}";
            if (f.DriveTotal > 0)
                sub += $" · 磁盘 {Format.Bytes(f.DriveTotal - f.DriveFree)}/{Format.Bytes(f.DriveTotal)}（剩 {Format.Bytes(f.DriveFree)}）";
            left.Children.Add(new TextBlock
            {
                Text = sub,
                FontSize = 11,
                Foreground = Res("TextSecondary"),
                Margin = new Thickness(0, 2, 0, 0)
            });

            if (f.DriveTotal > 0)
            {
                var bar = new ProgressBar
                {
                    Height = 4,
                    Margin = new Thickness(0, 6, 0, 0),
                    Maximum = 100,
                    Value = Math.Clamp((f.DriveTotal - f.DriveFree) * 100.0 / f.DriveTotal, 0, 100),
                    Foreground = (Brush)Application.Current.Resources["AccentBrush"],
                    Background = Res("BorderSoft")
                };
                left.Children.Add(bar);
            }

            Grid.SetColumn(left, 0);
            row.Children.Add(left);

            var open = MakeButton("打开", false);
            open.Margin = new Thickness(10, 0, 0, 0);
            open.VerticalAlignment = VerticalAlignment.Center;
            open.Click += (_, _) => { try { Shell.Open(f.Path); } catch { } };
            Grid.SetColumn(open, 1);
            row.Children.Add(open);

            _folders.Children.Add(row);
        }
    }

    private void RenderRecent(RecentPlayCache cache, string source)
    {
        _recent.Children.Clear();
        _recentNote.Text = $"数据时间 {cache.At:MM-dd HH:mm}（{source}）· 官方两周窗口";

        if (cache.Games.Count == 0)
        {
            _recent.Children.Add(Hint("这条渠道这两周没有游玩记录（空列表 ≠ 没拿到，两者本页区分显示）"));
            return;
        }

        var max = Math.Max(1, cache.Games.Max(g => g.MinutesTwoWeeks));
        foreach (var g in cache.Games.Take(10))
        {
            var row = new Grid { Margin = new Thickness(0, 5, 0, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });

            var name = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(g.Name) ? "AppID " + g.AppId : g.Name,
                FontSize = 12,
                Foreground = Res("TextPrimary"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(name, 0);
            row.Children.Add(name);

            var bar = new ProgressBar
            {
                Height = 8,
                Maximum = max,
                Value = g.MinutesTwoWeeks,
                Foreground = (Brush)Application.Current.Resources["AccentBrush"],
                Background = Res("BorderSoft"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0)
            };
            Grid.SetColumn(bar, 1);
            row.Children.Add(bar);

            var text = new TextBlock
            {
                Text = $"{Format.Duration(TimeSpan.FromMinutes(g.MinutesTwoWeeks))} / {Format.Duration(TimeSpan.FromMinutes(g.MinutesForever))}",
                FontSize = 11,
                Foreground = Res("TextSecondary"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            text.ToolTip = "两周时长 / 累计时长";
            Grid.SetColumn(text, 2);
            row.Children.Add(text);

            _recent.Children.Add(row);
        }
    }

    private void RenderChanges(List<GameEntry> games)
    {
        _changes.Children.Clear();
        var current = InventorySnapshotStore.FromGames(games);
        var previous = InventorySnapshotStore.Load();
        var diff = InventorySnapshotStore.Compare(previous, current);

        if (!diff.HasBaseline)
        {
            _changeNote.Text = "还没有基线：点上面「记为基线」存一份，下次打开就能看到这段时间的变化";
            return;
        }

        _changeNote.Text = $"对比基线 {diff.PreviousAt:MM-dd HH:mm}";
        if (diff.IsEmpty)
        {
            _changes.Children.Add(Hint("与基线一致：没有新游戏、没有卸载、时长没涨"));
            return;
        }

        if (diff.Added.Count > 0)
            _changes.Children.Add(ChangeLine("新增", diff.Added.Count + " 个", string.Join("、", diff.Added.Take(5)) + (diff.Added.Count > 5 ? " …" : ""), true));

        if (diff.Removed.Count > 0)
            _changes.Children.Add(ChangeLine("不再出现", diff.Removed.Count + " 个", string.Join("、", diff.Removed.Take(5)) + (diff.Removed.Count > 5 ? " …" : ""), false));

        if (diff.Grew.Count > 0)
        {
            var top = diff.Grew.Take(5).Select(g => $"{g.Name} +{Format.Duration(TimeSpan.FromMinutes(g.DeltaMinutes))}");
            _changes.Children.Add(ChangeLine("时长增长", Format.Duration(TimeSpan.FromMinutes(diff.MinutesDelta)), string.Join("、", top), true));
        }

        if (diff.SizeDelta != 0)
            _changes.Children.Add(ChangeLine("库占用", (diff.SizeDelta > 0 ? "+" : "") + Format.Bytes(diff.SizeDelta), "已安装游戏的 SizeOnDisk 合计变化", diff.SizeDelta > 0));
    }

    private void RenderDoctor(List<GameEntry> games)
    {
        _doctor.Children.Clear();
        var issues = InventoryDoctor.Check(games);
        if (issues.Count == 0)
        {
            _doctor.Children.Add(Hint("没有发现问题：每款已安装游戏的目录都在，没有重复的 appmanifest。"));
            return;
        }

        _doctor.Children.Add(Hint($"发现 {issues.Count} 条（{issues.Count(i => i.Level == IssueLevel.Warn)} 条要处理，其余只是提示）"));
        foreach (var issue in issues)
        {
            var stack = new StackPanel { Margin = new Thickness(0, 6, 0, 6) };
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(new TextBlock
            {
                Text = issue.Level == IssueLevel.Warn ? "要处理" : "提示",
                FontSize = 10.5,
                Foreground = issue.Level == IssueLevel.Warn
                    ? (Brush)Application.Current.Resources["DangerBrush"]
                    : Res("TextSecondary"),
                Width = 48,
                VerticalAlignment = VerticalAlignment.Center
            });
            head.Children.Add(new TextBlock
            {
                Text = issue.Title,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = Res("TextPrimary"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(head);
            stack.Children.Add(new TextBlock
            {
                Text = issue.Detail,
                FontSize = 11,
                Foreground = Res("TextSecondary"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(48, 2, 0, 0)
            });

            if (!string.IsNullOrEmpty(issue.Path) && Directory.Exists(issue.Path))
            {
                var open = MakeButton("打开目录", false);
                open.FontSize = 11;
                open.Padding = new Thickness(10, 3, 10, 3);
                open.Margin = new Thickness(48, 4, 0, 0);
                open.HorizontalAlignment = HorizontalAlignment.Left;
                open.Click += (_, _) => { try { Shell.Open(issue.Path!); } catch { } };
                stack.Children.Add(open);
            }

            _doctor.Children.Add(stack);
        }
    }

    private void ExportCsv()
    {
        try
        {
            var games = LibraryService.LoadAll();
            var dir = Path.Combine(AppPaths.Root, "export");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"inventory-{DateTime.Now:yyyyMMdd-HHmmss}.csv");

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("appid,name,installed,minutes,size_on_disk,last_played,library");
            foreach (var g in games.OrderByDescending(g => g.PlaytimeMinutes))
            {
                sb.Append(g.AppId).Append(',')
                  .Append(Csv(g.Name)).Append(',')
                  .Append(g.Installed ? "1" : "0").Append(',')
                  .Append(g.PlaytimeMinutes).Append(',')
                  .Append(g.SizeOnDisk).Append(',')
                  .Append(g.LastPlayedUnix > 0 ? DateTimeOffset.FromUnixTimeSeconds(g.LastPlayedUnix).LocalDateTime.ToString("yyyy-MM-dd HH:mm") : "").Append(',')
                  .Append(Csv(g.LibraryRoot)).Append('\n');
            }
            File.WriteAllText(file, sb.ToString(), System.Text.Encoding.UTF8);
            Toast.Show("已导出：" + file, "ok", 6000);
            Shell.Open(dir);
        }
        catch (Exception ex)
        {
            Toast.Show("导出失败：" + ex.Message, "err");
        }
    }

    private static string Csv(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var need = s.Contains(',') || s.Contains('"') || s.Contains('\n');
        var v = s.Replace("\"", "\"\"");
        return need ? "\"" + v + "\"" : v;
    }

    // ── 小部件 ────────────────────────────────────────────────────────────

    private Border Card(string title, StackPanel body, TextBlock? note = null)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary"),
            Margin = new Thickness(0, 0, 0, 6)
        });
        if (note != null)
        {
            note.FontSize = 11;
            note.Foreground = Res("TextSecondary");
            note.TextWrapping = TextWrapping.Wrap;
            note.Margin = new Thickness(0, 0, 0, 4);
            stack.Children.Add(note);
        }
        stack.Children.Add(body);
        return new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = Res("CardBg"),
            BorderBrush = Res("BorderSoft"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 12, 0, 0),
            Child = stack
        };
    }

    private Border Stat(string label, string value, string hint)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = Res("TextSecondary") });
        stack.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary"),
            Margin = new Thickness(0, 2, 0, 0)
        });
        stack.Children.Add(new TextBlock
        {
            Text = hint,
            FontSize = 10.5,
            Foreground = Res("TextSecondary"),
            Margin = new Thickness(0, 2, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });

        return new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = Res("HoverBg"),
            BorderBrush = Res("BorderSoft"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 10, 10),
            MinWidth = 150,
            Child = stack
        };
    }

    private Border ChangeLine(string tag, string amount, string detail, bool positive)
    {
        var stack = new StackPanel();
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock
        {
            Text = tag,
            FontSize = 11,
            Foreground = Res("TextSecondary"),
            Width = 66
        });
        head.Children.Add(new TextBlock
        {
            Text = amount,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = positive ? (Brush)Application.Current.Resources["AccentBrush"] : Res("TextSecondary")
        });
        stack.Children.Add(head);
        stack.Children.Add(new TextBlock
        {
            Text = detail,
            FontSize = 11,
            Foreground = Res("TextSecondary"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(66, 2, 0, 0)
        });

        return new Border
        {
            Padding = new Thickness(0, 5, 0, 5),
            Child = stack
        };
    }

    private static TextBlock Hint(string text) => new()
    {
        Text = text,
        FontSize = 11.5,
        Foreground = (Brush)Application.Current.Resources["TextSecondary"],
        TextWrapping = TextWrapping.Wrap
    };

    private static Button MakeButton(string text, bool accent)
    {
        return new Button
        {
            Content = text,
            Style = (Style)Application.Current.Resources[accent ? "PrimaryButton" : "GhostButton"],
            Margin = new Thickness(0, 0, 8, 8),
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];
}
