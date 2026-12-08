using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SteamHelper.Inv;

public sealed class SnapshotItem
{
    [JsonPropertyName("id")] public long AppId { get; set; }
    [JsonPropertyName("n")] public string Name { get; set; } = "";
    [JsonPropertyName("m")] public int Minutes { get; set; }
    [JsonPropertyName("i")] public bool Installed { get; set; }
    [JsonPropertyName("s")] public long Size { get; set; }
}

public sealed class InventorySnapshot
{
    [JsonPropertyName("at")] public DateTime At { get; set; }
    [JsonPropertyName("v")] public int Version { get; set; } = 1;
    [JsonPropertyName("items")] public List<SnapshotItem> Items { get; set; } = new();
}

public sealed class GrownGame
{
    public long AppId { get; init; }
    public string Name { get; init; } = "";
    public int DeltaMinutes { get; init; }
}

public sealed class InventoryDiff
{
    public DateTime? PreviousAt { get; init; }
    public List<string> Added { get; init; } = new();
    public List<string> Removed { get; init; } = new();
    public List<GrownGame> Grew { get; init; } = new();
    public int MinutesDelta { get; init; }
    public long SizeDelta { get; init; }
    public bool HasBaseline => PreviousAt != null;
    public bool IsEmpty => Added.Count == 0 && Removed.Count == 0 && Grew.Count == 0 && SizeDelta == 0;
}

/// <summary>
/// 库存快照：把「这次看到的所有游戏 + 时长 + 是否安装 + 占用」落盘，
/// 下次打开就能回答「自上次以来多了什么、时长涨了多少、哪个游戏被卸载了」。
///
/// 只落与本机有关的数字，不含任何账号凭证；文件在 <c>%APPDATA%\SteamHelper\inventory-snap.json</c>。
/// </summary>
public static class InventorySnapshotStore
{
    private static readonly string File = Path.Combine(AppPaths.Root, "inventory-snap.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static InventorySnapshot? Load()
    {
        try
        {
            if (!System.IO.File.Exists(File)) return null;
            var snap = JsonSerializer.Deserialize<InventorySnapshot>(System.IO.File.ReadAllText(File), Json);
            return snap?.Items.Count > 0 ? snap : null;
        }
        catch
        {
            return null;
        }
    }

    public static void Save(InventorySnapshot snap)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            System.IO.File.WriteAllText(File, JsonSerializer.Serialize(snap, Json));
        }
        catch { }
    }

    public static InventorySnapshot FromGames(IEnumerable<GameEntry> games)
    {
        var snap = new InventorySnapshot { At = DateTime.Now };
        foreach (var g in games)
        {
            if (g.AppId <= 0) continue;
            snap.Items.Add(new SnapshotItem
            {
                AppId = g.AppId,
                Name = g.Name,
                Minutes = g.PlaytimeMinutes,
                Installed = g.Installed,
                Size = g.SizeOnDisk
            });
        }
        return snap;
    }

    /// <summary>
    /// 对比。时长只算「涨」，降下来的（换账号、缓存回退）不当成变化报出来，
    /// 否则每次同步完都会冒出「时长 -300 小时」这种假警报。
    /// </summary>
    public static InventoryDiff Compare(InventorySnapshot? previous, InventorySnapshot current)
    {
        if (previous == null) return new InventoryDiff();

        var old = new Dictionary<long, SnapshotItem>();
        foreach (var it in previous.Items) old[it.AppId] = it;

        var added = new List<string>();
        var grew = new List<GrownGame>();
        var removed = new List<string>();
        int minutesDelta = 0;
        long sizeDelta = 0;

        var seen = new HashSet<long>();
        foreach (var it in current.Items)
        {
            seen.Add(it.AppId);
            if (!old.TryGetValue(it.AppId, out var prev))
            {
                added.Add(string.IsNullOrWhiteSpace(it.Name) ? "AppID " + it.AppId : it.Name);
                continue;
            }
            var delta = it.Minutes - prev.Minutes;
            if (delta > 0)
            {
                minutesDelta += delta;
                grew.Add(new GrownGame { AppId = it.AppId, Name = it.Name, DeltaMinutes = delta });
            }
            sizeDelta += it.Size - prev.Size;
        }

        foreach (var it in previous.Items)
        {
            if (seen.Contains(it.AppId)) continue;
            removed.Add(string.IsNullOrWhiteSpace(it.Name) ? "AppID " + it.AppId : it.Name);
        }

        return new InventoryDiff
        {
            PreviousAt = previous.At,
            Added = added.OrderBy(a => a, StringComparer.CurrentCulture).ToList(),
            Removed = removed.OrderBy(a => a, StringComparer.CurrentCulture).ToList(),
            Grew = grew.OrderByDescending(g => g.DeltaMinutes).Take(8).ToList(),
            MinutesDelta = minutesDelta,
            SizeDelta = sizeDelta
        };
    }
}
