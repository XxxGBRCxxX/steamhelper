using System.Windows;

namespace SteamHelper;

/// <summary>统一的「登录抓 Cookie」入口：任何取不到数据的地方都跳到这里。</summary>
public static class CookieLogin
{
    /// <summary>打开内置浏览器登录，返回抓到的 steamLoginSecure（取消/失败返回 null）。</summary>
    public static string? Capture(Window? owner = null)
    {
        var win = new CookieWindow();
        if (owner != null && owner.IsLoaded) win.Owner = owner;
        return win.ShowDialog() == true ? win.Captured : null;
    }

    /// <summary>登录并直接写入设置（窗口里已有风险说明），成功返回 true。</summary>
    public static bool ShowAndSave(Window? owner = null)
    {
        var value = Capture(owner);
        if (string.IsNullOrEmpty(value)) return false;

        App.Settings.Data.Cookie = value;
        App.Settings.Save();
        Notifications.Add("已保存网页 Cookie", "登录态数据现在可以读取了。", "warn");
        _ = CookieSync.RunAsync();   // 存完就自动把登录态数据拉一遍
        Toast.Show("Cookie 已保存（风险凭证，可随时在设置里清除）", "warn", 5000);
        return true;
    }
}
