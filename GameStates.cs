using System.IO;
using System.Text.Json;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>
/// 游戏状态标记（在玩 / 已通关 / 弃坑 / 待玩）。存在 game-states.json。
/// 库页卡片左上角会画一条色带，右键可改，也能在分类下拉里按状态筛。
/// </summary>
public static class GameStates
{
    public static readonly (string Key, string Label, Color Color)[] All =
    {
        ("playing", "在玩",   Color.FromRgb(0x3F, 0x7D, 0xF6)),
        ("cleared", "已通关", Color.FromRgb(0x2C, 0xA0, 0x6A)),
        ("dropped", "弃坑",   Color.FromRgb(0xE5, 0x53, 0x4B)),
        ("backlog", "待玩",   Color.FromRgb(0xF0, 0xA0, 0x20)),
    };

    private static string FilePath => Path.Combine(AppPaths.Root, "game-states.json");
    private static Dictionary<string, string>? _cache;

    private static Dictionary<string, string> Map
    {
        get
        {
            if (_cache != null) return _cache;
            try
            {
                _cache = File.Exists(FilePath)
                    ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)) ?? new()
                    : new();
            }
            catch { _cache = new(); }
            return _cache;
        }
    }

    public static string? Get(long appId)
        => Map.TryGetValue(appId.ToString(), out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;

    public static void Set(long appId, string? state)
    {
        try
        {
            var key = appId.ToString();
            if (string.IsNullOrWhiteSpace(state)) Map.Remove(key);
            else Map[key] = state!;
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Map,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { App.LogError(ex, "GameStates.Set"); }
    }

    /// <summary>状态的中文名（找不到就回空串）。</summary>
    public static string LabelOf(string? key)
        => All.FirstOrDefault(s => s.Key == key).Label ?? "";

    public static Color ColorOf(string? key)
        => All.FirstOrDefault(s => s.Key == key).Color;
}
