using System.IO;

namespace SteamHelper.Inv;

/// <summary>
/// 一个 Steam 库文件夹（<c>libraryfolders.vdf</c> 里的一个条目）。
///
/// 唯一真相源是 Valve 自己的 VDF：`path` / `label` / `contentid` / `totalsize` / `apps`。
/// 磁盘容量与剩余空间用 <see cref="DriveInfo"/> 现算（VDF 里的 totalsize 经常是 0 或过期）。
/// </summary>
public sealed class LibraryFolderInfo
{
    public string Path { get; init; } = "";
    public string Label { get; init; } = "";
    public long ContentId { get; init; }
    /// <summary>VDF 里记录的已用字节（经常是 0，只作参考）。</summary>
    public long ReportedUsed { get; init; }
    public long DriveTotal { get; init; }
    public long DriveFree { get; init; }
    /// <summary>该库下 appmanifest 的条数（= 装在这里的游戏数）。</summary>
    public int GameCount { get; init; }
    /// <summary>该库下 appmanifest 的 SizeOnDisk 合计。</summary>
    public long GameBytes { get; init; }

    public bool IsPrimary { get; init; }

    public double UsedPercent
        => DriveTotal <= 0 ? 0 : Math.Clamp((DriveTotal - DriveFree) * 100.0 / DriveTotal, 0, 100);

    public string Title => string.IsNullOrWhiteSpace(Label) ? Path : $"{Label}（{Path}）";
}

/// <summary>
/// 库文件夹扫描：把 `<c>steamapps/libraryfolders.vdf</c>` 与实际的 appmanifest 对起来。
/// 与 <c>LibraryService.GetLibraryRoots</c> 的区别是这里要「每个库多少游戏、占多少、盘还剩多少」，
/// 供库存总览页一次性画出来，不用为每个库再读一遍目录。
/// </summary>
public static class LibraryFolders
{
    public static List<LibraryFolderInfo> Scan(IEnumerable<GameEntry> games)
    {
        var byRoot = new Dictionary<string, (int count, long bytes)>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in games)
        {
            if (!g.Installed || string.IsNullOrEmpty(g.LibraryRoot)) continue;
            var key = Normalize(g.LibraryRoot);
            byRoot.TryGetValue(key, out var acc);
            byRoot[key] = (acc.count + 1, acc.bytes + Math.Max(0, g.SizeOnDisk));
        }

        var result = new List<LibraryFolderInfo>();
        var primary = Normalize(SteamContext.SteamPath);

        foreach (var (path, label, contentId, reported) in ReadVdf())
        {
            var key = Normalize(path);
            byRoot.TryGetValue(key, out var acc);
            var (total, free) = DriveOf(path);
            result.Add(new LibraryFolderInfo
            {
                Path = path,
                Label = label,
                ContentId = contentId,
                ReportedUsed = reported,
                DriveTotal = total,
                DriveFree = free,
                GameCount = acc.count,
                GameBytes = acc.bytes,
                IsPrimary = string.Equals(key, primary, StringComparison.OrdinalIgnoreCase)
            });
        }

        // VDF 里没有、但游戏确实装在那儿的目录（手工搬过库、VDF 被删过）也要露出来，
        // 否则「游戏数对不上」永远查不到原因。
        foreach (var (key, acc) in byRoot)
        {
            if (result.Any(r => string.Equals(Normalize(r.Path), key, StringComparison.OrdinalIgnoreCase))) continue;
            var (total, free) = DriveOf(key);
            result.Add(new LibraryFolderInfo
            {
                Path = key,
                Label = "",
                DriveTotal = total,
                DriveFree = free,
                GameCount = acc.count,
                GameBytes = acc.bytes,
                IsPrimary = string.Equals(key, primary, StringComparison.OrdinalIgnoreCase)
            });
        }

        return result
            .OrderByDescending(r => r.IsPrimary)
            .ThenByDescending(r => r.GameBytes)
            .ToList();
    }

    /// <summary>读 libraryfolders.vdf；读不到就退回主库目录（与 GetLibraryRoots 同一套兜底）。</summary>
    private static List<(string path, string label, long contentId, long reported)> ReadVdf()
    {
        var list = new List<(string, string, long, long)>();
        var main = SteamContext.SteamPath;
        if (string.IsNullOrEmpty(main)) return list;

        var file = System.IO.Path.Combine(main, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(file))
        {
            list.Add((main, "", 0, 0));
            return list;
        }

        try
        {
            var root = Vdf.ParseFile(file);
            if (root.TryGetValue("libraryfolders", out var lf) && lf is Dictionary<string, object> folders)
            {
                foreach (var (_, value) in folders)
                {
                    if (value is not Dictionary<string, object> lib) continue;
                    var path = Vdf.Str(lib, "path").Replace("\\\\", "\\");
                    if (string.IsNullOrWhiteSpace(path)) continue;
                    list.Add((path, Vdf.Str(lib, "label"), Vdf.Long(lib, "contentid"), Vdf.Long(lib, "totalsize")));
                }
            }
        }
        catch
        {
            // VDF 坏了就当没有，退回主目录
        }

        if (list.Count == 0) list.Add((main, "", 0, 0));
        return list;
    }

    private static (long total, long free) DriveOf(string path)
    {
        try
        {
            var root = System.IO.Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root)) return (0, 0);
            var di = new DriveInfo(root);
            if (!di.IsReady) return (0, 0);
            return (di.TotalSize, di.AvailableFreeSpace);
        }
        catch
        {
            return (0, 0);
        }
    }

    private static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try { return System.IO.Path.GetFullPath(path).TrimEnd('\\', '/'); }
        catch { return path.TrimEnd('\\', '/'); }
    }
}
