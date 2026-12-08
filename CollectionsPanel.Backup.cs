using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace SteamHelper;

/// <summary>
/// 收藏夹备份管理：把当前收藏导出成一个 JSON 文件（可放任意目录），也能从文件恢复。
/// 备份目录默认 %APPDATA%\SteamHelper\collections-backup。
/// </summary>
public partial class CollectionsPanel
{
    private static string BackupDir
    {
        get
        {
            var dir = Path.Combine(AppPaths.Root, "collections-backup");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>收藏夹备份工具行：备份 / 恢复 / 打开目录。</summary>
    private FrameworkElement BuildBackupRow()
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 8, 0, 0)
        };

        var backup = new Button
        {
            Content = "备份收藏…",
            Style = (Style)Application.Current.Resources["GhostButton"],
            Height = 32,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "把当前所有收藏夹导出成一个 JSON 文件"
        };
        backup.Click += (_, _) => ExportBackup();

        var restore = new Button
        {
            Content = "从备份恢复…",
            Style = (Style)Application.Current.Resources["GhostButton"],
            Height = 32,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "从之前导出的 JSON 恢复收藏夹（会先确认，再覆盖同名收藏夹）"
        };
        restore.Click += (_, _) => ImportBackup();

        var openDir = new Button
        {
            Content = "打开备份目录",
            Style = (Style)Application.Current.Resources["GhostButton"],
            Height = 32,
            Padding = new Thickness(12, 0, 12, 0)
        };
        openDir.Click += (_, _) =>
        {
            try { SteamContext.OpenFolder(BackupDir); }
            catch (Exception ex) { Toast.Show("打开目录失败：" + ex.Message, "error", 5000); }
        };

        row.Children.Add(backup);
        row.Children.Add(restore);
        row.Children.Add(openDir);
        return row;
    }

    /// <summary>导出：只存「名字 + 成员 + 排除」，不存 Steam 内部 id（换机器也能用）。</summary>
    private void ExportBackup()
    {
        try
        {
            var data = new BackupFile
            {
                SavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "",
                Collections = _file.Collections.Values
                    .Where(c => !c.IsReadOnly)
                    .Select(c => new BackupCollection
                    {
                        Name = c.Name,
                        Added = c.Added.ToList(),
                        Removed = c.Removed.ToList()
                    })
                    .ToList()
            };

            var dlg = new SaveFileDialog
            {
                Title = "备份收藏夹",
                Filter = "收藏夹备份 (*.json)|*.json",
                FileName = $"SteamHelper-收藏备份-{DateTime.Now:yyyyMMdd-HHmm}.json",
                InitialDirectory = BackupDir
            };

            if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;

            File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(data,
                new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

            var count = data.Collections.Count;
            _status.Text = $"已备份 {count} 个收藏夹到 {dlg.FileName}";
            Toast.Show($"已备份 {count} 个收藏夹", "ok", 6000);
        }
        catch (Exception ex)
        {
            App.LogError(ex, "CollectionsPanel.ExportBackup");
            Toast.Show("备份失败：" + ex.Message, "error", 6000);
        }
    }

    /// <summary>从备份恢复：同名收藏夹会被覆盖（先确认），不动 Steam 自带与智能筛选。</summary>
    private void ImportBackup()
    {
        try
        {
            var dlg = new OpenFileDialog
            {
                Title = "选择收藏夹备份",
                Filter = "收藏夹备份 (*.json)|*.json|所有文件 (*.*)|*.*",
                InitialDirectory = BackupDir
            };
            if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;

            var data = JsonSerializer.Deserialize<BackupFile>(File.ReadAllText(dlg.FileName));
            if (data?.Collections == null || data.Collections.Count == 0)
            {
                Toast.Show("这个文件里没有收藏夹数据。", "warn", 5000);
                return;
            }

            var existingNames = new HashSet<string>(
                _file.Collections.Values.Where(c => !c.IsReadOnly).Select(c => c.Name),
                StringComparer.OrdinalIgnoreCase);

            var overwrite = data.Collections.Count(c => existingNames.Contains(c.Name));
            if (MessageBox.Show(
                    $"这个备份包含 {data.Collections.Count} 个收藏夹（{data.SavedAt}）" + Environment.NewLine +
                    (overwrite > 0 ? $"其中 {overwrite} 个与现有同名，会被覆盖。" : "没有同名收藏夹，会全部新建。") +
                    Environment.NewLine + Environment.NewLine +
                    "恢复只改编辑区，点「保存到 Steam」才真正写盘。继续吗？",
                    "从备份恢复", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            _snapshot = _file;
            var restored = 0;

            foreach (var b in data.Collections)
            {
                if (string.IsNullOrWhiteSpace(b.Name)) continue;
                var target = CollectionsService.GetOrCreate(_file, b.Name.Trim());
                if (target == null || target.IsReadOnly) continue;

                target.Added.Clear();
                target.Removed.Clear();
                foreach (var id in b.Added) if (!target.Added.Contains(id)) target.Added.Add(id);
                foreach (var id in b.Removed) if (!target.Removed.Contains(id)) target.Removed.Add(id);
                restored++;
            }

            _selectedId = _file.Collections.Values.FirstOrDefault(c => !c.IsReadOnly)?.Id ?? _selectedId;
            RenderCollections();
            _status.Text = $"已恢复 {restored} 个收藏夹（还没写盘，点「保存到 Steam」生效）";
            Toast.Show($"已恢复 {restored} 个收藏夹", "ok", 7000);
        }
        catch (Exception ex)
        {
            App.LogError(ex, "CollectionsPanel.ImportBackup");
            Toast.Show("恢复失败：" + ex.Message, "error", 7000);
        }
    }

    private sealed class BackupFile
    {
        public string SavedAt { get; set; } = "";
        public string Version { get; set; } = "";
        public List<BackupCollection> Collections { get; set; } = new();
    }

    private sealed class BackupCollection
    {
        public string Name { get; set; } = "";
        public List<long> Added { get; set; } = new();
        public List<long> Removed { get; set; } = new();
    }
}
