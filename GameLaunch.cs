using System.Windows;

namespace SteamHelper;

/// <summary>启动游戏前的保护：如果这个游戏的本地存档比云记录新，先提醒再启动。</summary>
public static class GameLaunch
{
    /// <summary>带云存档检查的启动；用户取消就什么都不做。</summary>
    public static void WithCloudCheck(long appId, string? name = null)
    {
        try
        {
            var risky = SteamHealth.CloudConflictRisk();
            if (risky.Contains(appId))
            {
                var answer = MessageBox.Show(
                    $"「{name ?? appId.ToString()}」的本地存档比 Steam 云记录更新，说明上次没同步成功。" + Environment.NewLine + Environment.NewLine +
                    "如果现在直接玩，Steam 可能会问你要哪一份存档；选错就会丢进度。" + Environment.NewLine + Environment.NewLine +
                    "建议：先启动一次让它同步完（或先退出游戏、联网等同步），再来玩。" + Environment.NewLine + Environment.NewLine +
                    "仍然现在启动吗？",
                    "云存档可能没同步", MessageBoxButton.YesNo, MessageBoxImage.Warning);

                if (answer != MessageBoxResult.Yes) return;
            }
        }
        catch { }

        SteamContext.LaunchGame(appId);
    }
}
