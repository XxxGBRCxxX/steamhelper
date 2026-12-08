using System.Text.Json;

namespace SteamHelper;

public record PlanItem(string Name, List<long> AppIds);

/// <summary>自动整理：按游玩时长 / 社区标签生成分类计划，也支持「导出给 AI → 导入 AI 结果」。</summary>
public static class AutoOrganizer
{
    private static readonly (string name, int min, int max)[] Buckets =
    {
        ("未玩过", 0, 0),
        ("1 小时以内", 1, 59),
        ("1–10 小时", 60, 599),
        ("10–50 小时", 600, 2999),
        ("50–200 小时", 3000, 11999),
        ("200 小时以上", 12000, int.MaxValue),
    };

    /// <summary>游玩时长落在哪个区间（与自动整理的分类同名）。</summary>
    public static string BucketOf(int minutes)
    {
        // Steam 偶尔会写出 -1（未知/退款），过去会落到最后的「200 小时以上」分支
        if (minutes <= 0) return "未玩过";

        foreach (var (name, min, max) in Buckets)
            if (minutes >= min && minutes <= max) return name;
        return "200 小时以上";
    }

    /// <summary>自动整理依据（可多选）。每组至少 MinPerGroup 个游戏，免得生成一堆只有一个游戏的夹子。</summary>
    /// <summary>分类依据：四者互斥（同一时间只用一种维度建立分组）。</summary>
    public enum OrganizeMode { Playtime, Category, Genre, CategoryAndGenre, Features }

    /// <summary>自动整理依据。Mode 互斥；Perfect 可与任意 Mode 叠加。</summary>
    public record OrganizeOptions(
        OrganizeMode Mode = OrganizeMode.Playtime,
        bool Perfect = false,
        int MinPerGroup = 1,
        int TagsPerGame = 2,
        IReadOnlyList<OrganizeMode>? Modes = null,   // 多选：按顺序各出一批收藏夹
        string PrefixStyle = "");                    // "A" = A/B/C…、"1" = 1/2/3…、"" = 不加前缀

    /// <summary>把序号变成前缀：0→A / 1，1→B / 2……</summary>
    public static string PrefixOf(string style, int index)
    {
        if (string.IsNullOrEmpty(style)) return "";
        if (style == "1") return (index + 1) + " · ";
        if (index < 26) return (char)('A' + index) + " · ";
        return (index + 1) + " · ";
    }

    public static List<PlanItem> Plan(IEnumerable<GameEntry> games, OrganizeOptions opt,
        IReadOnlyDictionary<long, List<string>> tags,
        IReadOnlyDictionary<long, string>? categories = null,
        IReadOnlyDictionary<long, string>? genres = null,
        Func<long, bool>? isPerfect = null)
    {
        var list = new List<PlanItem>();
        var all = games.ToList();
        var min = Math.Max(1, opt.MinPerGroup);

        var modes = opt.Modes is { Count: > 0 } ? opt.Modes : new List<OrganizeMode> { opt.Mode };
        for (var mi = 0; mi < modes.Count; mi++)
        {
        var mode = modes[mi];
        var prefix = PrefixOf(opt.PrefixStyle, mi);
        var startIdx = list.Count;
        switch (mode)
        {
            case OrganizeMode.Playtime:
                foreach (var (bucketName, lo, hi) in Buckets)
                {
                    var ids = all.Where(g => g.PlaytimeMinutes >= lo && g.PlaytimeMinutes <= hi).Select(g => g.AppId).ToList();
                    // 与其它维度一致：不足 MinPerGroup 个就不建这个夹子（过去这条分支忽略 min，
                    // 用户设了「每组至少 3 个」仍会得到一堆只有一个游戏的收藏夹）
                    if (ids.Count >= min) list.Add(new PlanItem("时长 · " + bucketName, ids));
                }
                break;

            case OrganizeMode.Category:
                // 分类 = 商店的 Categories：单人 / 多人 / 含成就 / 支持手柄 / 家庭共享 …（一个游戏可同时属于多个）
                AddGroupsMulti(list, all, min, 0, "分类 · ", g => SplitValues(categories, g.AppId));
                break;

            case OrganizeMode.Genre:
                // 标签 = Steam 社区标签（第一人称射击 / 立体声 / 第三人称 …），不再用 Genres
                AddGroupsMulti(list, all, min, 0, "标签 · ",
                    g => TakeTags(tags, g.AppId, opt.TagsPerGame));
                break;

            case OrganizeMode.Features:
                // 功能类：只看「支持手柄 / 多人合作 / 云存档 / 家庭共享 / 含成就 / 免费」这些
                // 与玩家人数无关的实用维度，方便按「能怎么玩」找游戏
                AddGroupsMulti(list, all, min, 0, "功能 · ",
                    g => SplitValues(categories, g.AppId).Where(IsFeatureCategory));
                break;

            case OrganizeMode.CategoryAndGenre:
                var combos = new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);
                foreach (var g in all)
                {
                    // 组合模式下分类侧不再用「成就」（它更像标记，不适合当一级分组）
                    var cats = SplitValues(categories, g.AppId)
                        .Where(c => !c.Contains("成就", StringComparison.OrdinalIgnoreCase)).ToList();
                    var gens = TakeTags(tags, g.AppId, opt.TagsPerGame).ToList();
                    if (cats.Count == 0 || gens.Count == 0) continue;
                    // 只取各自第一个，避免组合爆炸（单人×动作、单人×冒险…）
                    // 第一个标签与第一个分类合成主收藏夹（如「单人 · 第一人称射击」）
                    var key = cats[0] + " · " + gens[0];
                    if (!combos.TryGetValue(key, out var itemIds)) combos[key] = itemIds = new List<long>();
                    if (!itemIds.Contains(g.AppId)) itemIds.Add(g.AppId);

                    // 第 2/3/… 个标签再各追加一个收藏夹「标签 · X」：
                    // 选了 2 项就是"第一个建主夹 + 第二个追加"，3 项同理，全部则每个标签都追加
                    for (var ti = 1; ti < gens.Count; ti++)
                    {
                        var extraKey = "标签 · " + gens[ti];
                        if (!combos.TryGetValue(extraKey, out var extraIds)) combos[extraKey] = extraIds = new List<long>();
                        if (!extraIds.Contains(g.AppId)) extraIds.Add(g.AppId);
                    }
                }
                foreach (var kv in combos.Where(k => k.Value.Count >= min).OrderByDescending(k => k.Value.Count))
                    list.Add(new PlanItem(kv.Key, kv.Value));
                break;
        }

        if (prefix.Length > 0)
            for (var k = startIdx; k < list.Count; k++)
                list[k] = new PlanItem(prefix + list[k].Name, list[k].AppIds);
        }

        // 完美通关是附加维度，不占 Mode
        if (opt.Perfect && isPerfect != null)
        {
            var perfectIds = all.Where(g => isPerfect(g.AppId)).Select(g => g.AppId).ToList();
            if (perfectIds.Count > 0)
            {
                // 已经按分类/标签分过的，完美通关再单独成一个夹，同时在名字里点明不冲突
                list.Add(new PlanItem("已完美通关", perfectIds));
            }
        }

        // 社区标签另用：caller 若要按社区标签建夹，可传 tags 后自行调用 BuildTagGroups
        _ = tags;
        return list;
    }

    /// <summary>按指定社区标签建夹（标签支持多选时用）。</summary>
    public static List<PlanItem> BuildTagGroups(List<GameEntry> games, IReadOnlyDictionary<long, List<string>> tags,
        IReadOnlyCollection<string> wanted, int minPerGroup = 1)
    {
        var list = new List<PlanItem>();
        foreach (var tag in wanted.Where(t => !string.IsNullOrWhiteSpace(t)))
        {
            var ids = games.Where(g => tags.TryGetValue(g.AppId, out var t) &&
                                       t.Any(x => string.Equals(x, tag, StringComparison.OrdinalIgnoreCase)))
                           .Select(g => g.AppId).ToList();
            if (ids.Count >= Math.Max(1, minPerGroup)) list.Add(new PlanItem("标签 · " + tag, ids));
        }
        return list;
    }

    private static void AddGroupsMulti(List<PlanItem> list, List<GameEntry> all, int min, int max,
        string prefix, Func<GameEntry, IEnumerable<string>> keysOf)
    {
        var map = new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in all)
        {
            foreach (var key in keysOf(g))
            {
                if (string.IsNullOrWhiteSpace(key)) continue;
                if (!map.TryGetValue(key, out var ids)) map[key] = ids = new List<long>();
                if (!ids.Contains(g.AppId)) ids.Add(g.AppId);
            }
        }
        foreach (var kv in map.Where(k => k.Value.Count >= min).OrderByDescending(k => k.Value.Count).Take(max <= 0 ? int.MaxValue : max))
            list.Add(new PlanItem(prefix + kv.Key, kv.Value));
    }

    /// <summary>把「单人、Steam 成就、家庭共享」这种串拆成多个值。</summary>
    private static IEnumerable<string> SplitValues(IReadOnlyDictionary<long, string>? map, long appId)
    {
        if (map == null || !map.TryGetValue(appId, out var raw) || string.IsNullOrWhiteSpace(raw)) yield break;
        foreach (var part in raw.Split(new[] { '、', ',', '，', '/' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var v = part.Trim();
            if (v.Length == 0) continue;
            // 过滤掉纯功能性噪音，它们当分类没有意义
            if (v.Contains("DUALSHOCK", StringComparison.OrdinalIgnoreCase) ||
                v.Contains("DualSense", StringComparison.OrdinalIgnoreCase) ||
                v.StartsWith("#category_", StringComparison.OrdinalIgnoreCase) ||
                v.Contains("自定义音量", StringComparison.OrdinalIgnoreCase) ||
                v.Contains("无需应对快速反应", StringComparison.OrdinalIgnoreCase) ||
                v.Contains("字幕", StringComparison.OrdinalIgnoreCase) ||
                v.Contains("远程同乐", StringComparison.OrdinalIgnoreCase) ||
                v.Contains("远程畅玩", StringComparison.OrdinalIgnoreCase) ||
                v.Contains("Steam 云", StringComparison.OrdinalIgnoreCase) ||
                v.Contains("集换式卡牌", StringComparison.OrdinalIgnoreCase) ||
                v.Contains("排名", StringComparison.OrdinalIgnoreCase) ||
                v.Contains("统计数据", StringComparison.OrdinalIgnoreCase) ||
                v.Contains("可选颜色", StringComparison.OrdinalIgnoreCase) ||
                v.Contains("随时保存", StringComparison.OrdinalIgnoreCase) ||
                v.Contains("立体声", StringComparison.OrdinalIgnoreCase) ||
                v.Contains("环绕声", StringComparison.OrdinalIgnoreCase) ||
                v.Contains("HDR", StringComparison.OrdinalIgnoreCase) ||
                v.Contains("Android", StringComparison.OrdinalIgnoreCase) ||
                v.Contains("iOS", StringComparison.OrdinalIgnoreCase))
                continue;
            yield return v;
        }
    }
    private static string? GenreOf(IReadOnlyDictionary<long, string>? genres, long appId)
    {
        if (genres == null || !genres.TryGetValue(appId, out var raw) || string.IsNullOrWhiteSpace(raw)) return null;
        var first = raw.Split(new[] { '、', ',', '，' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return string.IsNullOrWhiteSpace(first) ? null : first.Trim();
    }

    /// <summary>生成一份给 AI 的文档（JSON），让 AI 只回分类结果。</summary>
    /// <summary>生成一封可以直接粘给 AI 的完整提示词（要求 + 数据 + 输出格式），AI 的回话粘回来即可解析。</summary>
    public static string ExportForAi(IEnumerable<GameEntry> games, IReadOnlyDictionary<long, List<string>> tags, string? extraRequirement = null)
    {
        var payload = new
        {
            games = games.Select(g =>
            {
                var ach = AchievementStore.Get(g.AppId);
                return new
                {
                    appid = g.AppId,
                    name = g.Name,
                    hours = Math.Round(g.PlaytimeMinutes / 60.0, 1),
                    hoursBucket = BucketOf(g.PlaytimeMinutes),
                    installed = g.Installed,
                    familyShared = g.IsFamily,
                    tags = tags.TryGetValue(g.AppId, out var t)
                        ? t.Select(TagGroups.Map).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                        : new List<string>(),
                    achievements = ach == null ? null : new
                    {
                        unlocked = ach.Value.unlocked,
                        total = ach.Value.total,
                        perfect = ach.Value.unlocked >= ach.Value.total
                    }
                };
            })
        };

        var data = JsonSerializer.Serialize(payload,
            new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("你是 Steam 游戏库整理助手。请把下面这批游戏分成若干分类，用来自动建立 Steam 收藏夹。");
        sb.AppendLine();
        sb.AppendLine("要求：");
        sb.AppendLine("1. 分类名用中文、简短（2~12 个字），用玩家熟悉的说法（如 动作、开放世界、魂类、双人合作）。");
        sb.AppendLine("2. 一个游戏可以同时进多个分类（最多 3 个）；分类总数控制在 15~40 个之间。");
        sb.AppendLine("3. 不要出现只有 1 个游戏的分类，除非该游戏确实独特到没有同类。");
        sb.AppendLine("4. appid 必须来自下面的数据，不许编造，也不许漏掉任何游戏。");
        if (!string.IsNullOrWhiteSpace(extraRequirement))
            sb.AppendLine("5. 额外要求（必须遵守，但输出格式不变）：" + extraRequirement.Trim());
        sb.AppendLine();
        sb.AppendLine("输出要求（很重要）：只回一段 JSON，不要任何解释、前言、总结；可以放在 ```json 代码块里。格式严格如下：");
        sb.AppendLine(@"{\""categories\"":[{\""name\"":\""分类名\"",\""appids\"":[730,570]}]}");
        sb.AppendLine();
        sb.AppendLine("游戏数据（JSON）：");
        sb.Append(data);
        return sb.ToString();
    }

    /// <summary>解析 AI 返回的分类 JSON（容忍 ```json 包裹与多余文字）。</summary>
    public static (List<PlanItem>? items, string error) ParseAiJson(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, "内容为空");

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return (null, "没找到 JSON 对象");

        var json = text[start..(end + 1)];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("categories", out var cats) || cats.ValueKind != JsonValueKind.Array)
                return (null, "JSON 里没有 categories 数组");

            var items = new List<PlanItem>();
            foreach (var c in cats.EnumerateArray())
            {
                var name = c.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(name)) continue;

                var ids = new List<long>();
                if (c.TryGetProperty("appids", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var a in arr.EnumerateArray())
                        if (a.ValueKind == JsonValueKind.Number) ids.Add(a.GetInt64());

                if (ids.Count > 0) items.Add(new PlanItem(name.Trim(), ids));
            }

            return items.Count > 0 ? (items, "") : (null, "categories 里没有有效分类");
        }
        catch (Exception ex)
        {
            return (null, "JSON 解析失败：" + ex.Message);
        }
    }

    /// <summary>「功能类」分类白名单：手柄 / 多人 / 云 / 家庭共享 / 成就 / 免费 等。</summary>
    private static bool IsFeatureCategory(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string[] keys =
        {
            "手柄", "多人", "合作", "联机", "云", "家庭共享", "成就", "免费",
            "跨平台", "远程同乐", "创意工坊", "VR", "控制器", "分屏", "本地"
        };
        foreach (var k in keys)
            if (name.Contains(k, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>取一个游戏参与分组的标签：TagsPerGame 决定前几个，<=0 表示全部。</summary>
    /// <summary>取一个游戏参与分组的标签：先按用户的合并规则归一，再去重、取前 N 个。</summary>
    private static IEnumerable<string> TakeTags(IReadOnlyDictionary<long, List<string>> tags, long appId, int perGame)
    {
        if (!tags.TryGetValue(appId, out var list) || list == null) return Enumerable.Empty<string>();
        var mapped = list.Where(t => !string.IsNullOrWhiteSpace(t))
                         .Select(TagGroups.Map)
                         .Where(t => !string.IsNullOrWhiteSpace(t))
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .ToList();
        return perGame <= 0 ? mapped : mapped.Take(perGame);
    }
}
