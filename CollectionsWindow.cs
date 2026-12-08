using System.Windows.Controls;

namespace SteamHelper;

/// <summary>分类与收藏的窗口外壳：内容由 CollectionsPanel 提供，便于同一套 UI 也内嵌进库页。</summary>
public class CollectionsWindow : DialogBase
{
    public CollectionsWindow(List<GameEntry> games) : base("分类与收藏", 1080, 860, scroll: false)
    {
        Body.Children.Add(new CollectionsPanel(games, Close));
    }
}