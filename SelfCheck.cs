using System.IO;
using System.Text.Json;

namespace SteamHelper;

/// <summary>
/// 轻量自检：把「最容易回归的纯逻辑」跑一遍，结果直接显示在日志页。
/// 不引第三方测试框架（离线环境装不了包），但能挡住这几类改坏：
/// 标签归并、时长分桶、AI JSON 解析、字节格式化、前缀解析。
/// </summary>
public static class SelfCheck
{
    public static (int passed, int failed, string report) Run()
    {
        var lines = new List<string>();
        var passed = 0;
        var failed = 0;

        void Check(string name, Func<bool> test)
        {
            bool ok;
            try { ok = test(); }
            catch (Exception ex) { ok = false; lines.Add($"✗ {name}（异常：{ex.Message}）"); failed++; return; }

            if (ok) { passed++; lines.Add($"✓ {name}"); }
            else { failed++; lines.Add($"✗ {name}"); }
        }

        // ① 标签归并：内置默认规则里「动作冒险」应归到「动作」
        Check("标签归并：动作冒险 → 动作", () => TagGroups.Map("动作冒险") == "动作");
        Check("标签归并：未配置的标签原样返回", () => TagGroups.Map("不存在的标签xyz") == "不存在的标签xyz");
        Check("标签归并：空串不崩", () => TagGroups.Map("") == "");

        // ② 时长分桶
        Check("时长分桶：0 → 未玩过", () => AutoOrganizer.BucketOf(0) == "未玩过");
        Check("时长分桶：30 → 1 小时以内", () => AutoOrganizer.BucketOf(30) == "1 小时以内");
        Check("时长分桶：600 → 10–50 小时", () => AutoOrganizer.BucketOf(600).Contains("10"));

        // ③ AI JSON 解析：带代码块围栏、带多余文字、缺字段
        Check("AI 解析：标准 JSON", () =>
        {
            var (items, err) = AutoOrganizer.ParseAiJson("{\"categories\":[{\"name\":\"动作\",\"appids\":[1,2]}]}");
            return items != null && items.Count == 1 && items[0].AppIds.Count == 2;
        });
        Check("AI 解析：```json 围栏", () =>
        {
            var (items, _) = AutoOrganizer.ParseAiJson("```json\n{\"categories\":[{\"name\":\"A\",\"appids\":[9]}]}\n```");
            return items != null && items.Count == 1;
        });
        Check("AI 解析：没有 categories 要报错", () =>
        {
            var (items, err) = AutoOrganizer.ParseAiJson("{\"foo\":1}");
            return items == null && err.Length > 0;
        });
        Check("AI 解析：空内容要报错", () => AutoOrganizer.ParseAiJson("   ").items == null);

        // ④ 字节格式化
        Check("大小：512 → B", () => CacheCleaner.Human(512).EndsWith("B"));
        Check("大小：2048 → KB", () => CacheCleaner.Human(2048).Contains("KB"));
        Check("大小：3MB → MB", () => CacheCleaner.Human(3L * 1024 * 1024).Contains("MB"));

        // ⑤ 顺序前缀
        Check("前缀：0 → A", () => AutoOrganizer.PrefixOf("A", 0).StartsWith("A"));
        Check("前缀：1 → B", () => AutoOrganizer.PrefixOf("A", 1).StartsWith("B"));
        Check("前缀：数字风格 0 → 1", () => AutoOrganizer.PrefixOf("1", 0).StartsWith("1"));
        Check("前缀：空风格不加前缀", () => AutoOrganizer.PrefixOf("", 3) == "");

        // ⑥ 状态标记读写往返（写到真实配置文件，测完还原）
        Check("状态标记：写入并读回", () =>
        {
            var before = GameStates.Get(999000001);
            GameStates.Set(999000001, "playing");
            var ok = GameStates.Get(999000001) == "playing" && GameStates.LabelOf("playing") == "在玩";
            GameStates.Set(999000001, before);
            return ok;
        });

        // ⑦ 速度记录：空数据也要能给出人话
        Check("速度记录：无样本时给提示", () => DownloadSpeedLog.Report().Contains("还没有下载速度记录"));

        // ⑧ 存档备份目录可创建
        Check("存档备份：目录可用", () => Directory.Exists(SaveBackup.Dir));

        var report = string.Join(Environment.NewLine, lines);
        return (passed, failed, report);
    }
}
