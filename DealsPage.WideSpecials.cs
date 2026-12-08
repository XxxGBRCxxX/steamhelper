using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>
/// 「推荐」的按标签检索：把 Steam 折扣列表拉宽（search/results?specials=1），
/// 再按本地标签缓存过滤。放在 partial 里，主文件只管展示。
/// </summary>
public partial class DealsPage
{
    private bool _wideLoaded;            // 是否已经拉过一次全站折扣池
    private readonly List<DealItem> _wide = new();

    /// <summary>用户点了「按标签筛」：标签为空就不联网；否则先把折扣池拉宽再筛。</summary>
    private async Task ApplyCustomTagsAsync(string? text)
    {
        _customTags = (text ?? "").Trim();
        _recommendOffset = 0;

        if (!_recommendMode)
        {
            Toast.Show("已记下标签；切到「推荐」就会按它筛", "ok", 4000);
            return;
        }

        if (_customTags.Length == 0)
        {
            Render();
            Toast.Show("已清除标签筛选", "ok", 4000);
            return;
        }

        if (!_wideLoaded)
        {
            StatusText.Text = "正在按标签检索全站折扣…";
            await LoadWideSpecialsAsync();
        }

        Render();
        var hit = FilterByCustomTags(CombinedPool()).Count;
        Toast.Show(hit > 0 ? $"标签「{_customTags}」命中 {hit} 个折扣" : $"标签「{_customTags}」没有命中，换个词试试", hit > 0 ? "ok" : "warn", 5000);
    }

    /// <summary>推荐候选池 = 官方特惠 + 全站折扣（去重）。</summary>
    private List<DealItem> CombinedPool()
    {
        if (_wide.Count == 0) return _recommended;

        var seen = new HashSet<long>();
        var list = new List<DealItem>();
        foreach (var d in _recommended.Concat(_wide))
        {
            if (seen.Add(d.AppId)) list.Add(d);
        }
        return list;
    }

    /// <summary>从 Steam 搜索页取「正在打折」的一批游戏（约 100 个），补进候选池。</summary>
    private async Task LoadWideSpecialsAsync()
    {
        _wideLoaded = true;
        try
        {
            // 能把标签换成 tagid 就用 tags= 精确检索（Steam 官方参数），否则退回关键词
            var tagIds = _customTags
                .Split(new[] { ",", "，", "、", " " }, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => StoreService.GetTagId(t.Trim()))
                .Where(id => id > 0)
                .Distinct()
                .ToList();

            var url = tagIds.Count > 0
                ? $"/search/results/?query&start=0&count=100&specials=1&infinite=1&cc=cn&l=schinese&sort_by=Reviews_DESC&tags={string.Join(",", tagIds)}"
                : "/search/results/?query&start=0&count=100&specials=1&infinite=1&cc=cn&l=schinese&sort_by=Reviews_DESC";
            var html = await Http.StoreGetAsync(url, TimeSpan.FromSeconds(18));
            if (string.IsNullOrWhiteSpace(html))
            {
                StatusText.Text = "没取到折扣列表（网络或代理问题），只能在你已有的推荐里筛。";
                return;
            }

            var ids = Regex.Matches(html, "data-ds-appid=\"(\\d{2,10})\"")
                .Select(m => long.TryParse(m.Groups[1].Value, out var v) ? v : 0)
                .Where(v => v > 0)
                .Distinct()
                .Take(100)
                .ToList();

            var known = new HashSet<long>(_recommended.Select(d => d.AppId));
            foreach (var id in ids)
            {
                if (known.Contains(id)) continue;
                _wide.Add(new DealItem
                {
                    AppId = id,
                    Name = "AppID " + id,
                    Final = "—"
                });
            }

            // 名字与价格：先用商店缓存补，缺的再并发拉一次（最多 40 个，避免请求过多）
            var need = _wide.Where(d => d.Name.StartsWith("AppID ", StringComparison.Ordinal)).Take(40).ToList();
            if (need.Count > 0)
            {
                StatusText.Text = $"正在补 {need.Count} 个折扣游戏的名称与标签…";
                using var gate = new SemaphoreSlim(6);
                var jobs = need.Select(async d =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        var info = await StoreService.GetAsync(d.AppId);
                        if (!string.IsNullOrWhiteSpace(info.Name)) d.Name = info.Name;
                        await StoreService.GetTagsAsync(d.AppId);
                    }
                    catch { }
                    finally { gate.Release(); }
                });
                await Task.WhenAll(jobs);
            }
        }
        catch (Exception ex)
        {
            App.LogError(ex, "DealsPage.LoadWideSpecials");
        }
    }
}
