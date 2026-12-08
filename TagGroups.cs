using System.IO;
using System.Text.Json;

namespace SteamHelper;

/// <summary>
/// 标签合并规则：把多个 Steam 社区标签视为同一个（例如「动作」「动作冒险」「动作角色扮演」都归到「动作」）。
/// 存在 %APPDATA%\SteamHelper\tag-groups.json，用户可在自动整理里自己编辑。
/// </summary>
public static class TagGroups
{
    public class Group
    {
        public string Name { get; set; } = "";
        public List<string> Tags { get; set; } = new();
    }

    private static string FilePath => Path.Combine(AppPaths.Root, "tag-groups.json");

    private static List<Group>? _cache;
    private static Dictionary<string, string>? _map;

    /// <summary>读规则；文件不存在时给一份合理的默认（可改可删）。</summary>
    public static List<Group> Load()
    {
        if (_cache != null) return _cache;
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var list = JsonSerializer.Deserialize<List<Group>>(json);
                if (list != null) return _cache = list;
            }
        }
        catch { }

        _cache = new List<Group>
        {
            new() { Name = "动作", Tags = new List<string> { "动作", "动作冒险", "动作角色扮演", "动作类 Rogue", "砍杀", "格斗" } },
            new() { Name = "射击", Tags = new List<string> { "射击", "第一人称射击", "第三人称射击", "双摇杆射击", "弹幕射击" } },
            new() { Name = "角色扮演", Tags = new List<string> { "角色扮演", "日系角色扮演", "团队角色扮演", "回合制角色扮演" } },
            new() { Name = "策略", Tags = new List<string> { "策略", "回合制策略", "即时战略", "塔防", "自动战斗" } },
            new() { Name = "模拟", Tags = new List<string> { "模拟", "生活模拟", "农场模拟", "建造", "城市营造" } },
            new() { Name = "冒险", Tags = new List<string> { "冒险", "点击冒险", "解谜", "视觉小说" } },
        };
        return _cache;
    }

    public static void Save(List<Group> groups)
    {
        try
        {
            _cache = groups;
            _map = null;
            Directory.CreateDirectory(AppPaths.Root);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(groups,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public static void Reload()
    {
        _cache = null;
        _map = null;
    }

    /// <summary>标签 → 归并后的名字（没命中任何规则就原样返回）。</summary>
    public static string Map(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return tag;
        if (_map == null)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in Load())
            {
                if (string.IsNullOrWhiteSpace(g.Name)) continue;
                foreach (var t in g.Tags)
                    if (!string.IsNullOrWhiteSpace(t)) map[t.Trim()] = g.Name.Trim();
            }
            _map = map;
        }
        return _map.TryGetValue(tag.Trim(), out var name) ? name : tag;
    }

    /// <summary>界面上的一句概况。</summary>
    public static string Describe()
    {
        var groups = Load();
        var tags = groups.Sum(g => g.Tags.Count);
        return groups.Count == 0
            ? "未配置标签合并规则"
            : $"{groups.Count} 组规则，共合并 {tags} 个标签";
    }
}
