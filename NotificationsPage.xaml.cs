using System.Windows;
using System.Windows.Controls;

namespace SteamHelper;

public partial class NotificationsPage : UserControl, IRefreshable
{
    public NotificationsPage()
    {
        InitializeComponent();
        Notifications.Changed += OnChanged;
        Unloaded += (_, _) => Notifications.Changed -= OnChanged;
    }

    private void OnChanged()
    {
        if (Dispatcher.CheckAccess()) Refresh();
        else Dispatcher.BeginInvoke(Refresh);
    }

    public void Refresh()
    {
        List.ItemsSource = null;
        List.ItemsSource = Notifications.Items.ToList();
        Empty.Visibility = Notifications.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Subtitle.Text = Notifications.Items.Count == 0
            ? "Hosts 修复、下载完成、账号切换这些事都会记在这里。"
            : $"共 {Notifications.Items.Count} 条，未读 {Notifications.UnreadCount} 条。";
    }

    private void MarkRead_Click(object sender, RoutedEventArgs e)
    {
        Notifications.MarkAllRead();
        Refresh();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("清空所有通知？", "通知", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        Notifications.Clear();
        Refresh();
    }
}
