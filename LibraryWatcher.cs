using System.IO;

namespace SteamHelper;

/// <summary>
/// 监听 Steam 的库变化（装/删游戏、改库文件夹），自动让缓存失效。
/// 只做失效标记，不主动重建界面 —— 用户下次进库页自然会重读。
/// </summary>
public static class LibraryWatcher
{
    private static FileSystemWatcher? _watcher;
    private static DateTime _lastBurst = DateTime.MinValue;

    public static void Start()
    {
        if (_watcher != null) return;

        try
        {
            var appsDir = Path.Combine(SteamContext.SteamPath, "steamapps");
            if (!Directory.Exists(appsDir)) return;

            _watcher = new FileSystemWatcher(appsDir)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                Filter = "*.*",
                EnableRaisingEvents = true
            };

            FileSystemEventHandler handler = (_, e) =>
            {
                // 只关心 appmanifest / libraryfolders
                var name = e.Name ?? "";
                if (!name.EndsWith(".acf", StringComparison.OrdinalIgnoreCase) &&
                    !name.EndsWith(".vdf", StringComparison.OrdinalIgnoreCase)) return;

                // 装游戏时会连续写十几个事件，2 秒内的合并成一次
                if ((DateTime.Now - _lastBurst).TotalSeconds < 2) return;
                _lastBurst = DateTime.Now;

                try
                {
                    LibraryService.Invalidate();
                    App.Note("Steam 库发生变化（" + name + "），已让缓存失效");

                    // 通知：解析 appmanifest_<id>.acf，猜出是哪个游戏
                    var appId = 0L;
                    if (name.StartsWith("appmanifest_", StringComparison.OrdinalIgnoreCase))
                        long.TryParse(new string(name.Where(char.IsDigit).ToArray()), out appId);

                    var gameName = appId > 0
                        ? StoreService.GetCached(appId)?.Name ?? ("AppID " + appId)
                        : null;

                    if (e.ChangeType == WatcherChangeTypes.Created && gameName != null)
                        Notifications.Add("新游戏入库", gameName + "（Steam 库新增）", "ok");
                    else if (e.ChangeType == WatcherChangeTypes.Deleted && gameName != null)
                        Notifications.Add("游戏已移除", gameName, "info");
                }
                catch { }
            };

            _watcher.Created += handler;
            _watcher.Changed += handler;
            _watcher.Deleted += handler;
            _watcher.Renamed += (_, e) => handler(_watcher, new FileSystemEventArgs(WatcherChangeTypes.Renamed,
                Path.GetDirectoryName(e.FullPath) ?? "", e.Name ?? ""));

            App.Note("已开始监听 Steam 库变化");
        }
        catch (Exception ex) { App.LogError(ex, "LibraryWatcher.Start"); }
    }
}
