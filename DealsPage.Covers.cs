using System.Windows.Controls;
using System.Windows.Threading;

namespace SteamHelper;

/// <summary>
/// 购买页的封面补齐：deal 列表里的游戏大多不在本机库缓存里，
/// CoverLoader 会去 CDN 取；取到后通过 CoverLoaded 事件回填到已经生成的卡片上。
/// </summary>
public partial class DealsPage
{
    private readonly Dictionary<long, List<Image>> _coverImgs = new();
    private bool _coverHooked;

    /// <summary>卡片建好后调用：有缓存直接贴，没有就登记等待异步回填。</summary>
    private void TrackCover(DealItem d, Image image)
    {
        try
        {
            if (d.Cover != null)
            {
                image.Source = d.Cover;
                return;
            }

            if (!_coverImgs.TryGetValue(d.AppId, out var list))
                _coverImgs[d.AppId] = list = new List<Image>();
            list.Add(image);

            HookCoverLoader();

            // 没缓存时 Load 会顺手排一次下载；下载完成由事件回填
            d.Cover = CoverLoader.Load(d.AppId);
            if (d.Cover != null) image.Source = d.Cover;
        }
        catch { }
    }

    private void HookCoverLoader()
    {
        if (_coverHooked) return;
        _coverHooked = true;

        CoverLoader.CoverLoaded += appId =>
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    var src = CoverLoader.Get(appId);
                    if (src == null) return;
                    if (!_coverImgs.TryGetValue(appId, out var imgs)) return;
                    foreach (var img in imgs) img.Source = src;
                    _coverImgs.Remove(appId);
                }), DispatcherPriority.Background);
            }
            catch { }
        };
    }

    /// <summary>列表被清空时丢掉等待队列，避免旧卡片被继续引用。</summary>
    private void ResetCoverQueue() => _coverImgs.Clear();
}
