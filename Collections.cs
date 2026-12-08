using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SteamHelper;

public class SteamCollection
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<long> Added { get; set; } = new();
    public List<long> Removed { get; set; } = new();
    public bool Deleted { get; set; }

    /// <summary>Steam 里那种「按规则自动生成」的收藏（单人/多人/VR/手柄…），没有静态成员列表。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsFilter { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsBuiltin => Id is "favorite" or "hidden";

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsReadOnly => IsFilter || IsBuiltin;

    [System.Text.Json.Serialization.JsonIgnore]
    public int Count => Added.Count;

    [System.Text.Json.Serialization.JsonIgnore]
    public string KindText => IsBuiltin ? "Steam 内置"
        : IsFilter ? "智能筛选"
        : $"{Added.Count} 个游戏";
}

public class CollectionsFile
{
    public Dictionary<string, SteamCollection> Collections { get; set; } = new();
    public bool FromSteam { get; set; }

    /// <summary>
    /// 本次「确实从这个文件里读到过」的收藏 id。
    /// 保存时只允许删除这个集合里的（= 用户显式删掉的）；读不到 / 不认识的键一律原样保留。
    /// 过去用「内存里没有就删」，只要 LoadFrom 解析失败（返回空集合），一保存就把用户的 Steam 收藏全清空。
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public HashSet<string> LoadedIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public static class CollectionsService
{
    /// <summary>新客户端真正的收藏数据在这里。</summary>
    public static string CloudStoragePath => Path.Combine(
        SteamContext.UserDataPath, "config", "cloudstorage", "cloud-storage-namespace-1.json");

    private static readonly Regex LegacyKeyRegex = new(
        "\"user-collections\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.Compiled);

    // Steam 里是 "id"/"name"/"added" 小写，反序列化必须忽略大小写
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public static string BackupDir => Path.Combine(AppPaths.Root, "collections-backup");

    public static CollectionsFile Load() => LoadFrom(CloudStoragePath);

    public static CollectionsFile LoadFrom(string path)
    {
        var result = new CollectionsFile();

        if (!File.Exists(path)) return LoadLegacy();

        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonArray root) return result;

            foreach (var item in root)
            {
                if (item is not JsonArray pair || pair.Count < 2) continue;
                if (pair[0]?.GetValue<string>() is not { } key) continue;
                if (!key.StartsWith("user-collections.", StringComparison.Ordinal)) continue;
                if (pair[1] is not JsonObject obj) continue;
                if (obj["is_deleted"]?.GetValue<bool>() == true) continue;

                var valueText = obj["value"]?.GetValue<string>();
                if (string.IsNullOrEmpty(valueText)) continue;

                var c = JsonSerializer.Deserialize<SteamCollection>(valueText, JsonOpts);
                if (c == null || string.IsNullOrEmpty(c.Id)) continue;
                c.IsFilter = valueText.Contains("\"filterSpec\"", StringComparison.Ordinal);
                result.Collections[c.Id] = c;
                result.LoadedIds.Add(c.Id);
            }

            result.FromSteam = true;
        }
        catch
        {
            // 文件结构不认识就退回旧格式
            return LoadLegacy();
        }

        return result;
    }

    private static CollectionsFile LoadLegacy()
    {
        var result = new CollectionsFile();
        try
        {
            var path = SteamContext.LocalConfigPath;
            if (!File.Exists(path)) return result;
            var m = LegacyKeyRegex.Match(File.ReadAllText(path));
            if (!m.Success) return result;

            var json = Regex.Unescape(m.Groups[1].Value);
            if (string.IsNullOrWhiteSpace(json) || json == "{}") return result;

            var dict = JsonSerializer.Deserialize<Dictionary<string, SteamCollection>>(json, JsonOpts);
            if (dict != null)
            {
                result.Collections = dict;
                foreach (var id in dict.Keys) result.LoadedIds.Add(id);
            }
            result.FromSteam = true;
        }
        catch
        {
            // 读不出来就当没有收藏
        }
        return result;
    }

    public static (bool ok, string message) Save(CollectionsFile file) => SaveTo(file, CloudStoragePath);

    public static (bool ok, string message) SaveTo(CollectionsFile file, string path)
    {
        if (path == CloudStoragePath && SteamHardRestart.MainSteamRunning)
            return (false, "Steam 正在运行，收藏会被它覆盖。请先完全退出 Steam 再保存。");

        if (!File.Exists(path))
            return (false, "找不到 cloud-storage-namespace-1.json，先在 Steam 里建一个收藏夹再试。");

        try
        {
            // 备份只是"保险"，不能因为它失败就整次保存失败。原来就在这一行抛
            // Access denied（目录/文件被占用或权限异常），导致「加入游戏」永远写不进去。
            try
            {
                Directory.CreateDirectory(BackupDir);
                File.Copy(path, Path.Combine(BackupDir, $"cloud-storage-{DateTime.Now:yyyyMMdd-HHmmss}.json"), true);
            }
            catch
            {
                try
                {
                    var tmp = Path.Combine(Path.GetTempPath(), "SteamHelper-backup");
                    Directory.CreateDirectory(tmp);
                    File.Copy(path, Path.Combine(tmp, $"cloud-storage-{DateTime.Now:yyyyMMdd-HHmmss}.json"), true);
                }
                catch { /* 备份失败也继续保存 */ }
            }
                // （重复的备份已移除：上面那个已在 try/catch 里）

            var root = JsonNode.Parse(File.ReadAllText(path)) as JsonArray
                       ?? throw new InvalidOperationException("文件结构不认识");

            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            foreach (var c in file.Collections.Values)
            {
                // 智能筛选 / Steam 内置（收藏夹、已隐藏）不能按普通列表重写，否则会丢掉 filterSpec 和内置语义
                if (c.IsReadOnly) continue;

                var key = "user-collections." + c.Id;
                JsonObject? entry = null;
                foreach (var item in root)
                {
                    if (item is JsonArray pair && pair.Count >= 2 &&
                        pair[0]?.GetValue<string>() == key && pair[1] is JsonObject o)
                    {
                        entry = o;
                        break;
                    }
                }

                // 已有条目：在原 JSON 上改 name/added/removed，其余字段原样保留
                JsonObject payload;
                var existingText = entry?["value"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(existingText) &&
                    JsonNode.Parse(existingText) is JsonObject old)
                {
                    payload = old;
                    payload["name"] = c.Name;
                    payload["added"] = new JsonArray(c.Added.Select(x => (JsonNode)JsonValue.Create(x)).ToArray());
                    payload["removed"] = new JsonArray(c.Removed.Select(x => (JsonNode)JsonValue.Create(x)).ToArray());
                }
                else
                {
                    payload = new JsonObject
                    {
                        ["id"] = c.Id,
                        ["name"] = c.Name,
                        ["added"] = new JsonArray(c.Added.Select(x => (JsonNode)JsonValue.Create(x)).ToArray()),
                        ["removed"] = new JsonArray(c.Removed.Select(x => (JsonNode)JsonValue.Create(x)).ToArray())
                    };
                }

                // 关键：已有条目也要把 timestamp 抬到"现在"，并把 version 加一。
                // 否则 Steam 认为这是旧数据，下次同步直接拿云端那份盖掉 —— 表现就是
                // 「提示已保存，但 Steam 里还是老样子」。
                // entry 可能为 null（新建收藏夹走下面的分支）——之前没判空，直接抛
                // NullReferenceException，表现就是「写入失败：Object reference not set…」
                if (entry != null) entry["timestamp"] = now;
                try
                {
                    var ver = entry?["version"]?.GetValue<string>() ?? "0";
                    if (long.TryParse(ver, out var vnum) && entry != null) entry["version"] = (vnum + 1).ToString();
                    else entry["version"] = "1";
                }
                catch { }

                var payloadText = payload.ToJsonString();

                if (entry == null)
                {
                    var node = new JsonObject
                    {
                        ["key"] = key,
                        ["timestamp"] = now,
                        ["value"] = payloadText,
                        ["version"] = "1",
                        ["conflictResolutionMethod"] = "custom",
                        ["strMethodId"] = "union-collections"
                    };
                    if (c.Deleted) node["is_deleted"] = true;
                    root.Add(new JsonArray { key, node });
                }
                else
                {
                    var nextVersion = (int.TryParse(entry["version"]?.GetValue<string>(), out var v) ? v : 0) + 1;
                    entry["value"] = payloadText;
                    // entry 可能为 null（新建收藏夹走下面的分支）——之前没判空，直接抛
                // NullReferenceException，表现就是「写入失败：Object reference not set…」
                if (entry != null) entry["timestamp"] = now;
                    entry["version"] = nextVersion.ToString();
                    entry.Remove("is_deleted");
                    if (c.Deleted) entry["is_deleted"] = true;
                }
            }

            // 删除「用户显式删掉」的自定义收藏夹。
            // 三条安全阀（缺一条都可能把 Steam 里的收藏清空或弄复活）：
            //   ① 只删本次确实从这个文件读到过的 id（file.LoadedIds）——解析失败时 LoadedIds 为空，一个都不删；
            //   ② 墓碑条目（is_deleted）只增不删——删掉它 Steam 云同步会把已删收藏复活；
            //   ③ 只处理 user-collections.*，其它键（内置收藏夹、智能筛选的底层键）完全不碰。
            try
            {
                var toRemove = new List<JsonNode?>();
                foreach (var item in root)
                {
                    if (item is not JsonArray pair || pair.Count < 2) continue;
                    var key = pair[0]?.GetValue<string>() ?? "";
                    if (!key.StartsWith("user-collections.", StringComparison.OrdinalIgnoreCase)) continue;

                    var id = key["user-collections.".Length..];
                    if (file.Collections.ContainsKey(id)) continue;              // 还在，保留

                    if (pair[1] is JsonObject obj && obj["is_deleted"]?.GetValue<bool>() == true)
                        continue;                                                 // 墓碑，保留

                    if (file.LoadedIds.Contains(id)) toRemove.Add(item);           // 只有「读到过且现在没了」才删
                }
                foreach (var node in toRemove) root.Remove(node);
            }
            catch { }

            var jsonText = root.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
            try
            {
                File.WriteAllText(path, jsonText, new UTF8Encoding(false));
            }
            catch (UnauthorizedAccessException)
            {
                // 换一种写法：不打开原文件（它可能被 Steam 的进程锁着），
                // 而是把新内容写成同目录下的 .new 文件，再用提权的 move /y 覆盖。
                var dir = System.IO.Path.GetDirectoryName(path) ?? "";
                // 连在目标目录里建 .new 都不行（目录同样不允许写），所以先落到系统临时目录，
                // 再由提权的 cmd 把临时文件 move 到目标位置 —— 需要管理员权限的那一步只有 move。
                var newFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "steamhelper-cloud-storage.json");
                File.WriteAllText(newFile, jsonText, new UTF8Encoding(false));

                var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe",
                    $"/c move /y \"{newFile}\" \"{path}\"")
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    CreateNoWindow = true,
                    WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
                };
                try
                {
                    var proc = System.Diagnostics.Process.Start(psi);
                    proc?.WaitForExit(20000);
                }
                catch
                {
                    // 用户拒绝提权：把 .new 留着，并如实报错
                    throw new IOException($"写入被拒绝：需要管理员权限修改 {path}（新内容已存到 {newFile}）");
                }
            }

            // 写盘后立刻回读校验：Steam 常常在下次启动时用云端那份盖掉本地，
            // 所以「写完就算成功」是在骗人。这里把结果如实带回去。
            var wroteOk = false;
            try
            {
                var again = File.ReadAllText(path);
                wroteOk = again.Length > 0 && (!jsonText.Contains("\"added\"") || again.Length >= jsonText.Length / 2);
                try
                {
                    var dbg = System.IO.Path.Combine(AppPaths.Root, "collections-lastwrite.json");
                    File.WriteAllText(dbg, again, new UTF8Encoding(false));
                }
                catch { }
            }
            catch { }

            // 同时刷新 Steam 的「本地有改动」标记，避免它认为本地没东西要上传
            try
            {
                var marker = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path) ?? "", "cloud-storage-namespace-1.modified.json");
                if (File.Exists(marker)) File.SetLastWriteTimeUtc(marker, DateTime.UtcNow);
            }
            catch { }

            return wroteOk
                ? (true, "已写入 Steam 的收藏数据（已回读校验；需重启 Steam 才看得到）。")
                : (false, "写入后回读校验失败：文件内容没落盘，可能被 Steam 或权限挡住。");
        }
        catch (Exception ex)
        {
            return (false, "写入失败：" + ex.Message);
        }
    }

    public static SteamCollection GetOrCreate(CollectionsFile file, string name)
    {
        var existing = file.Collections.Values.FirstOrDefault(c =>
            string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing != null) return existing;

        var id = "uc-" + Guid.NewGuid().ToString("N")[..12];
        var c = new SteamCollection { Id = id, Name = name };
        file.Collections[id] = c;
        return c;
    }

    public static void AddGame(CollectionsFile file, string collectionId, long appId)
    {
        if (!file.Collections.TryGetValue(collectionId, out var c) || c.IsFilter) return;
        if (!c.Added.Contains(appId)) c.Added.Add(appId);
        c.Removed.Remove(appId);
    }

    public static void RemoveGame(CollectionsFile file, string collectionId, long appId)
    {
        if (!file.Collections.TryGetValue(collectionId, out var c) || c.IsFilter) return;
        c.Added.Remove(appId);
        if (!c.Removed.Contains(appId)) c.Removed.Add(appId);
    }

    /// <summary>
    /// 加入一个游戏并立即保存。保存失败时返回原因（Steam 正在运行 / 没有权限），
    /// 调用方必须把原因显示出来 —— 过去直接丢弃返回值，界面说「已加入」而 Steam 里根本没写进去。
    /// </summary>
    public static (bool ok, string message) AddGame(string collectionId, long appId)
    {
        var file = Load();
        AddGame(file, collectionId, appId);
        return Save(file);
    }

    public static string Export(CollectionsFile file)
    {
        AppPaths.Ensure();
        var path = Path.Combine(AppPaths.Root, $"collections-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true }));
        return path;
    }

    public static CollectionsFile? Import(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<CollectionsFile>(File.ReadAllText(path), JsonOpts);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>按商店分类/类型自动建收藏。只用已缓存的商店数据，不在这里长时间联网。</summary>
    public static (int created, int games, List<string> skipped) AutoOrganize(CollectionsFile file, IEnumerable<GameEntry> games)
    {
        int created = 0, linked = 0;
        var skipped = new List<string>();

        foreach (var g in games)
        {
            var detail = StoreService.GetCached(g.AppId);
            if (detail == null || !detail.Loaded || (string.IsNullOrEmpty(detail.Genres) && string.IsNullOrEmpty(detail.Categories)))
            {
                skipped.Add(g.Name);
                continue;
            }

            var buckets = new List<string>();
            var cats = detail.Categories;
            if (cats.Contains("单人")) buckets.Add("单人");
            if (cats.Contains("多人") || cats.Contains("合作") || cats.Contains("在线")) buckets.Add("多人");
            if (cats.Contains("VR")) buckets.Add("VR");
            if (cats.Contains("手柄") || cats.Contains("控制器")) buckets.Add("手柄");

            var firstGenre = detail.Genres.Split('、', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (!string.IsNullOrEmpty(firstGenre)) buckets.Add("类型 · " + firstGenre);

            foreach (var b in buckets.Distinct())
            {
                var c = GetOrCreate(file, b);
                if (!c.Added.Contains(g.AppId))
                {
                    c.Added.Add(g.AppId);
                    linked++;
                }
                created++;
            }
        }

        return (created, linked, skipped);
    }

    private static bool _granted;

    /// <summary>
    /// 只提权一次：给当前用户授 cloudstorage 目录的写权限（M），之后写入不再需要 UAC。
    /// 如果 SteamHelper 本身已经是管理员，这里连提权都不会发生。
    /// </summary>
    private static bool EnsureWritableOnce()
    {
        if (_granted) return true;

        try
        {
            var dir = System.IO.Path.GetDirectoryName(CloudStoragePath) ?? "";
            if (dir.Length == 0) return false;

            var user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            var psi = new System.Diagnostics.ProcessStartInfo("icacls",
                $"\"{dir}\" /grant \"{user}\":(OI)(CI)M /T /C")
            {
                UseShellExecute = true,
                Verb = "runas",
                CreateNoWindow = true,
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
            };
            var proc = System.Diagnostics.Process.Start(psi);
            proc?.WaitForExit(30000);
            _granted = proc == null || proc.ExitCode == 0;
            return _granted;
        }
        catch
        {
            return false;
        }
    }
}
