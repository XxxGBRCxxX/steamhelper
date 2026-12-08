using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace SteamHelper;

public partial class LogsPage : UserControl, IRefreshable
{
    public LogsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();
    }

    public void Refresh()
    {
        var sb = new StringBuilder();

        sb.AppendLine("=== 本次运行的接口抓取记录 ===");
        if (Session.Diagnostics.Count == 0)
        {
            sb.AppendLine("（还没有抓取过。先在「我的」或「设置」里点一次同步 / 诊断 Cookie。）");
        }
        else
        {
            foreach (var line in Session.Diagnostics) sb.AppendLine(line);
        }
        sb.AppendLine();

        var crash = Path.Combine(AppPaths.Root, "logs", "crash.log");
        sb.AppendLine("=== 崩溃日志（" + crash + "）===");
        try
        {
            if (File.Exists(crash))
            {
                var text = File.ReadAllText(crash);
                if (text.Length > 200_000) text = text[^200_000..];
                sb.AppendLine(text);
            }
            else
            {
                sb.AppendLine("（没有崩溃记录）");
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("读取失败：" + ex.Message);
        }
        sb.AppendLine();

        sb.AppendLine("=== Cookie 诊断原文 ===");
        var debugDir = Path.Combine(AppPaths.Root, "logs", "debug");
        try
        {
            if (Directory.Exists(debugDir))
            {
                var dirs = Directory.GetDirectories(debugDir);
                Array.Sort(dirs);
                Array.Reverse(dirs);
                var newest = dirs.FirstOrDefault();
                if (newest != null)
                {
                    sb.AppendLine("最新一次：" + newest);
                    foreach (var file in Directory.GetFiles(newest))
                    {
                        var len = new FileInfo(file).Length;
                        sb.AppendLine($"  {Path.GetFileName(file)}  {len} 字节");
                    }
                }
                else
                {
                    sb.AppendLine("（没有保存过诊断原文）");
                }
            }
            else
            {
                sb.AppendLine("（没有保存过诊断原文；点一次「诊断 Cookie」就会生成）");
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("读取失败：" + ex.Message);
        }

        _fullLog = sb.ToString();
        LogBox.Text = _fullLog;
        StatusText.Text = $"崩溃日志：{(File.Exists(crash) ? "有" : "无")} · 诊断目录：{debugDir}";
    }

    private string _fullLog = "";
    private bool _timerWired;
    private readonly System.Windows.Threading.DispatcherTimer _autoTimer =
        new() { Interval = TimeSpan.FromSeconds(10) };

    private void AutoRefresh_Changed(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!_timerWired)
            {
                _timerWired = true;
                _autoTimer.Tick += (_, _) => { try { Refresh_Click(this, new RoutedEventArgs()); } catch { } };
                Unloaded += (_, _) => _autoTimer.Stop();
            }

            if (AutoRefreshCheck.IsChecked == true) _autoTimer.Start();
            else _autoTimer.Stop();
        }
        catch { }
    }

    private void Wrap_Changed(object sender, RoutedEventArgs e)
    {
        try
        {
            LogBox.TextWrapping = WrapCheck.IsChecked == true ? TextWrapping.Wrap : TextWrapping.NoWrap;
            LogBox.HorizontalScrollBarVisibility = WrapCheck.IsChecked == true
                ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        }
        catch { }
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e) => ApplyFilter();

    /// <summary>按关键字过滤日志（每行包含才算），空关键词显示全部。</summary>
    private void ApplyFilter()
    {
        try
        {
            var key = FilterBox.Text.Trim();
            if (key.Length == 0)
            {
                LogBox.Text = _fullLog;
                FilterHint.Text = "";
                return;
            }

            var lines = _fullLog.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
                .Where(l => l.Contains(key, StringComparison.OrdinalIgnoreCase))
                .ToList();

            LogBox.Text = string.Join(Environment.NewLine, lines);
            FilterHint.Text = $"命中 {lines.Count} 行";
            if (lines.Count > 0) LogBox.ScrollToHome();
        }
        catch { }
    }

    private void DiagPack_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出诊断包",
                Filter = "压缩包 (*.zip)|*.zip",
                FileName = DiagnosticPack.DefaultName,
                InitialDirectory = AppPaths.Root
            };
            if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;

            var (path, message) = DiagnosticPack.Build(dlg.FileName);
            if (path == null) { Toast.Show(message, "error", 6000); return; }

            Toast.Show(message + "，已选中该文件", "ok", 6000);
            try { Shell.Open(System.IO.Path.GetDirectoryName(path)!); } catch { }
        }
        catch (Exception ex)
        {
            App.LogError(ex, "LogsPage.DiagPack");
            Toast.Show("导出失败：" + ex.Message, "error", 6000);
        }
    }

    private void SelfCheck_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var (passed, failed, report) = SelfCheck.Run();
            LogBox.Text = "=== 逻辑自检 ===" + Environment.NewLine +
                          $"通过 {passed} · 失败 {failed}" + Environment.NewLine + Environment.NewLine + report;
            FilterHint.Text = failed == 0 ? "全部通过" : $"{failed} 项失败";
            Toast.Show(failed == 0 ? $"自检全通过（{passed} 项）" : $"自检有 {failed} 项失败", failed == 0 ? "ok" : "warn", 6000);
        }
        catch (Exception ex)
        {
            Toast.Show("自检出错：" + ex.Message, "error", 6000);
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

    private void OpenDir_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.Combine(AppPaths.Root, "logs");
        Directory.CreateDirectory(dir);
        SteamContext.OpenFolder(dir);
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(LogBox.Text ?? "");
            Toast.Show("日志已复制到剪贴板", "ok");
        }
        catch
        {
            Toast.Show("复制失败（剪贴板被占用）", "error");
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var crash = Path.Combine(AppPaths.Root, "logs", "crash.log");
        if (!File.Exists(crash))
        {
            Toast.Show("没有崩溃记录可导出。", "warn");
            return;
        }

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = "SteamHelper-crash-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log",
            Filter = "日志|*.log|文本|*.txt"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            File.Copy(crash, dlg.FileName, true);
            Toast.Show("已导出到 " + dlg.FileName, "ok", 6000);
        }
        catch (Exception ex)
        {
            Toast.Show("导出失败：" + ex.Message, "error", 6000);
        }
    }

    private void Dump_Click(object sender, RoutedEventArgs e)
    {
        if (Session.RawResponses.Count == 0)
        {
            Toast.Show("本次还没抓过任何接口，先去点一次「同步登录态数据」或「诊断 Cookie」。", "warn", 5000);
            return;
        }

        try
        {
            var candidates = new[]
            {
                Path.Combine(AppPaths.Root, "logs", "debug"),
                Path.Combine(Path.GetTempPath(), "SteamHelper", "debug"),
                Path.Combine(AppContext.BaseDirectory, "debug"),
            };

            var stamp = "manual-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string? dir = null;
            var why = "";
            foreach (var baseDir in candidates)
            {
                try
                {
                    var probe = Path.Combine(baseDir, stamp);
                    Directory.CreateDirectory(probe);
                    dir = probe;
                    break;
                }
                catch (Exception ex)
                {
                    why += baseDir + "：" + ex.Message + "\n";
                }
            }

            if (dir == null)
            {
                Toast.Show("没有可写目录：\n" + why, "error", 8000);
                return;
            }
            Directory.CreateDirectory(dir);
            var n = 0;
            var failed = 0;
            foreach (var kv in Session.RawResponses)
            {
                try
                {
                    var name = new string(kv.Key.Where(char.IsLetterOrDigit).ToArray());
                    if (name.Length > 60) name = name[^60..];
                    File.WriteAllText(Path.Combine(dir, name + ".txt"), kv.Value ?? "(null)");
                    n++;
                }
                catch { failed++; }
            }

            Refresh();
            if (failed == 0) Toast.Show($"已导出 {n} 份原文到 {dir}", "ok", 6000);
            else Toast.Show($"导出 {n} 份，{failed} 份失败（{dir}）", "warn", 6000);
        }
        catch (Exception ex)
        {
            Toast.Show("导出失败：" + ex.Message, "error", 6000);
        }
    }
    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var crash = Path.Combine(AppPaths.Root, "logs", "crash.log");
            SafeDelete(crash);
            Refresh();
            Toast.Show("已清空崩溃日志", "ok");
        }
        catch (Exception ex)
        {
            Toast.Show("清空失败：" + ex.Message, "error");
        }
    }

    /// <summary>删日志：可能被只读属性或别的进程占着，清属性后重试，仍失败就说清原因。</summary>
    private static void SafeDelete(string path)
    {
        if (!File.Exists(path)) return;
        for (var i = 0; i < 3; i++)
        {
            try
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
                return;
            }
            catch (UnauthorizedAccessException) { System.Threading.Thread.Sleep(150); }
            catch (IOException) { System.Threading.Thread.Sleep(150); }
        }
        throw new IOException("删不掉 " + Path.GetFileName(path) + "：文件可能被别的程序占着，或目录只读");
    }
}
