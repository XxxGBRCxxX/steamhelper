using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace SteamHelper;

/// <summary>
/// 下载速度记录：把下载过程中的速度样本按「Steam CellID（下载地区）」和时段存下来，
/// 用来看「哪个地区/哪个时间段真的快」。程序改不了 Steam 的下载地区，只能给依据。
/// </summary>
public static class DownloadSpeedLog
{
    public sealed class Sample
    {
        public DateTime At { get; set; }
        public long BytesPerSec { get; set; }
        public int CellId { get; set; }
    }

    private static string FilePath => Path.Combine(AppPaths.Root, "download-speeds.json");
    private static List<Sample>? _cache;
    private static DateTime _lastWrite = DateTime.MinValue;

    /// <summary>Steam 当前的下载地区编号（HKCU\Software\Valve\Steam\CellID）。拿不到回 0。</summary>
    public static int CurrentCellId()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var v = key?.GetValue("CellID");
            return v is int i ? i : int.TryParse(v?.ToString(), out var n) ? n : 0;
        }
        catch { return 0; }
    }

    public static List<Sample> Load()
    {
        if (_cache != null) return _cache;
        try
        {
            _cache = File.Exists(FilePath)
                ? JsonSerializer.Deserialize<List<Sample>>(File.ReadAllText(FilePath)) ?? new()
                : new();
        }
        catch { _cache = new(); }
        return _cache;
    }

    /// <summary>记一条样本（调用方自己控制频率，建议 10 秒一次）。只留最近 500 条。</summary>
    public static void Add(long bytesPerSec)
    {
        try
        {
            if (bytesPerSec <= 0) return;
            // 30 秒内不重复记，避免轮询灌满
            if ((DateTime.Now - _lastWrite).TotalSeconds < 30) return;
            _lastWrite = DateTime.Now;

            var list = Load();
            list.Add(new Sample
            {
                At = DateTime.Now,
                BytesPerSec = bytesPerSec,
                CellId = CurrentCellId()
            });

            if (list.Count > 500) list.RemoveRange(0, list.Count - 500);

            var snapshot = list.ToList();
            _ = Task.Run(() =>
            {
                try { File.WriteAllText(FilePath, JsonSerializer.Serialize(snapshot)); } catch { }
            });
        }
        catch { }
    }

    /// <summary>汇总：按地区（CellID）给最佳/平均速度，再给最近的样本。</summary>
    public static string Report()
    {
        var list = Load();
        if (list.Count == 0)
            return "还没有下载速度记录。下一次下载时程序会自动采样（约每 30 秒一条）。";

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"共 {list.Count} 条样本，最近一条：{list[^1].At:MM-dd HH:mm}（{CacheCleaner.Human(list[^1].BytesPerSec)}/s）");
        sb.AppendLine();

        foreach (var g in list.GroupBy(x => x.CellId).OrderByDescending(g => g.Max(x => x.BytesPerSec)))
        {
            var label = g.Key == 0 ? "未知地区" : "CellID " + g.Key;
            sb.AppendLine($"{label}：{g.Count()} 条　峰值 {CacheCleaner.Human(g.Max(x => x.BytesPerSec))}/s　" +
                          $"平均 {CacheCleaner.Human((long)g.Average(x => x.BytesPerSec))}/s");
        }

        sb.AppendLine();
        sb.AppendLine("最近 10 条：");
        foreach (var s in list.OrderByDescending(x => x.At).Take(10))
            sb.AppendLine($"  {s.At:MM-dd HH:mm:ss}　{(s.CellId == 0 ? "未知" : s.CellId.ToString())}　{CacheCleaner.Human(s.BytesPerSec)}/s");

        var best = list.MaxBy(x => x.BytesPerSec);
        if (best != null)
        {
            sb.AppendLine();
            sb.AppendLine($"最好的一次：{best.At:MM-dd HH:mm}，{CacheCleaner.Human(best.BytesPerSec)}/s" +
                          (best.CellId == 0 ? "" : $"，地区 CellID {best.CellId}"));
            sb.AppendLine("提示：Steam 设置 → 下载 → 下载地区，可以换到峰值最高的那个；换完下同一个游戏再对比一次。");
        }

        return sb.ToString();
    }

    public static void Clear()
    {
        try
        {
            _cache = new();
            if (File.Exists(FilePath)) File.Delete(FilePath);
        }
        catch { }
    }
}
