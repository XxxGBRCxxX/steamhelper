using System.IO;
using System.Text.Json;

namespace SteamHelper;

public class NotifyItem
{
    public DateTime Time { get; set; } = DateTime.Now;
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string Kind { get; set; } = "info";
    public bool Read { get; set; }

    public string TimeText => Time.ToString("MM-dd HH:mm");
    public string Dot => Kind switch
    {
        "ok" => "#4CAF7D",
        "warn" => "#E5A020",
        "error" => "#E5534B",
        _ => "#3F7DF6"
    };
}

public static class Notifications
{
    private static readonly string FilePath = Path.Combine(AppPaths.Root, "notifications.json");
    private static readonly object Lock = new();
    private static List<NotifyItem> _items = new();

    public static event Action? Changed;

    public static IReadOnlyList<NotifyItem> Items
    {
        get { lock (Lock) { return _items.ToList(); } }
    }

    public static int UnreadCount
    {
        get { lock (Lock) { return _items.Count(i => !i.Read); } }
    }

    public static void Load()
    {
        try
        {
            AppPaths.Ensure();
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<List<NotifyItem>>(File.ReadAllText(FilePath));
                lock (Lock) { _items = loaded ?? new List<NotifyItem>(); }
            }
        }
        catch
        {
            lock (Lock) { _items = new List<NotifyItem>(); }
        }
    }

    /// <summary>
    /// 写一条通知。调用方常常在后台线程（文件监听 / 取价循环 / 网络回调），
    /// 所以这里先封送到 UI 线程：过去直接改 List 并建托盘图标，会偶发
    /// "Collection was modified" 崩溃，或在非 UI 线程创建 NotifyIcon 直接抛异常。
    /// </summary>
    public static void Add(string title, string body, string kind = "info")
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action(() => Add(title, body, kind)));
            return;
        }

        lock (Lock)
        {
            if (_items.Count == 0) Load();
            _items.Insert(0, new NotifyItem { Title = title, Body = body, Kind = kind, Time = DateTime.Now });
            if (_items.Count > 200) _items.RemoveRange(200, _items.Count - 200);
            Save();
        }

        Changed?.Invoke();
        try { Tray.Notify(title, body); } catch { /* 托盘还没初始化时忽略 */ }
    }

    public static void MarkAllRead()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action(MarkAllRead));
            return;
        }

        lock (Lock)
        {
            foreach (var i in _items) i.Read = true;
            Save();
        }
        Changed?.Invoke();
    }

    public static void Clear()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action(Clear));
            return;
        }

        lock (Lock)
        {
            _items.Clear();
            Save();
        }
        Changed?.Invoke();
    }

    private static void Save()
    {
        try
        {
            AppPaths.Ensure();
            // 快照 + 原子写：后台线程正在读、或进程中途退出时都不会留下半份 json
            List<NotifyItem> snapshot;
            lock (Lock) { snapshot = _items.ToList(); }

            var json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });
            var tmp = FilePath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllText(tmp, json);
            File.Move(tmp, FilePath, true);
        }
        catch
        {
            // 通知写不进去不影响功能
        }
    }
}
