using System.Windows;
using System.Windows.Controls;

namespace SteamHelper;

/// <summary>
/// 统一的「游戏右键菜单」构建器：库页 / 购买页 / 收藏面板共用同一套通用动作，
/// 各页只追加自己特有的项（收藏关注、降价提醒、移出收藏夹…）。
/// </summary>
public static class GameContextMenu
{
    /// <summary>一页能提供的上下文：没有的能力传 null，菜单里就不出现那一项。</summary>
    public sealed class Options
    {
        public long AppId { get; init; }
        public string Name { get; init; } = "";
        public string? InstallPath { get; init; }
        public bool Installed { get; init; }
        public Window? Owner { get; init; }

        /// <summary>页面特有项，插在「通用项」之后。</summary>
        public List<(string Label, Action Run)> Extra { get; } = new();

        /// <summary>点完需要刷新的回调（隐藏游戏、加入收藏夹之后用）。</summary>
        public Action? AfterChange { get; init; }
    }

    public static ContextMenu Build(Options o)
    {
        var menu = new ContextMenu();

        menu.Items.Add(Item(o.Installed ? "通过 Steam 启动" : "在 Steam 里安装",
            o.Installed ? "\uE768" : "\uE896",
            o.Installed
                ? () => GameLaunch.WithCloudCheck(o.AppId, o.Name)
                : () => Shell.Open($"steam://install/{o.AppId}")));

        menu.Items.Add(Item("打开商店页", "\uE774",
            () => Shell.Open($"https://store.steampowered.com/app/{o.AppId}/")));

        if (!string.IsNullOrWhiteSpace(o.InstallPath) && o.Installed)
            menu.Items.Add(Item("打开安装目录", "\uE838", () => SteamContext.OpenFolder(o.InstallPath!)));

        menu.Items.Add(new Separator());

        menu.Items.Add(Item("复制游戏名", "\uE8C8", () =>
        {
            try { Clipboard.SetText(o.Name); Toast.Show("已复制：" + o.Name, "ok", 3000); }
            catch (Exception ex) { Toast.Show("复制失败：" + ex.Message, "error", 4000); }
        }));

        menu.Items.Add(Item("复制 AppID", "\uE8C8", () =>
        {
            try { Clipboard.SetText(o.AppId.ToString()); Toast.Show("已复制 AppID：" + o.AppId, "ok", 3000); }
            catch { }
        }));

        if (o.Extra.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var (label, run) in o.Extra)
                menu.Items.Add(Item(label, "\uE8EC", run));
        }

        return menu;
    }

    private static MenuItem Item(string text, string glyph, Action click)
    {
        var mi = new MenuItem { Header = text };
        try { mi.Icon = glyph; } catch { }
        mi.Click += (_, _) =>
        {
            try { click(); }
            catch (Exception ex) { Toast.Show("操作失败：" + ex.Message, "error", 5000); }
        };
        return mi;
    }
}
