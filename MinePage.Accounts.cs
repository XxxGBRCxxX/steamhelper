using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>
/// 「我的」页的账号增删、Steam 令牌窗口、交易确认入口。
/// 账号的增删都只动 loginusers.vdf 或本程序自己的登记表，绝不碰 Steam 的密码与云存档。
/// </summary>
public partial class MinePage
{
    private void AddAccount_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new AddAccountDialog { Owner = Window.GetWindow(this) };
            if (dlg.ShowDialog() != true) return;

            var (ok, message) = AccountsExtra.Register(dlg.AccountName, dlg.PersonaName);
            Toast.Show(message, ok ? "ok" : "warn", 7000);
            if (ok) LoadAccounts();
        }
        catch (Exception ex)
        {
            App.LogError(ex, "MinePage.AddAccount");
            Toast.Show("添加失败：" + ex.Message, "error", 6000);
        }
    }

    private void OpenTrade_Click(object sender, RoutedEventArgs e)
        => OpenLink("https://steamcommunity.com/my/tradeoffers", "交易报价");

    private void OpenInventory_Click(object sender, RoutedEventArgs e)
        => OpenLink("https://steamcommunity.com/my/inventory", "我的库存");

    private void OpenMarket_Click(object sender, RoutedEventArgs e)
        => OpenLink("https://steamcommunity.com/market/", "社区市场");

    private void OpenWishlist_Click(object sender, RoutedEventArgs e)
        => OpenLink("https://store.steampowered.com/wishlist/", "愿望单");

    private void OpenFriends_Click(object sender, RoutedEventArgs e)
        => OpenLink("https://steamcommunity.com/my/friends/", "好友列表");

    private static void OpenLink(string url, string name)
    {
        try
        {
            Shell.Open(url);
            Toast.Show($"已在浏览器打开{name}", "info", 3000);
        }
        catch (Exception ex) { Toast.Show("打开失败：" + ex.Message, "error", 5000); }
    }

    /// <summary>一行「忘记」按钮：让 Steam 不再记住这个账号。</summary>
    private Button ForgetButton(SteamAccount acc, Action reload)
    {
        var btn = new Button
        {
            Content = "忘记",
            Style = (Style)FindResource("GhostButton"),
            Height = 26,
            Padding = new Thickness(9, 0, 9, 0),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = acc.AutoLogin ? "当前账号不能删，先切换到别的账号" : "让 Steam 不再记住这个账号（会先备份 loginusers.vdf）",
            IsEnabled = !acc.AutoLogin
        };

        btn.Click += (_, e) =>
        {
            e.Handled = true;
            try
            {
                if (MessageBox.Show(
                        $"让 Steam 忘掉「{(string.IsNullOrWhiteSpace(acc.PersonaName) ? acc.AccountName : acc.PersonaName)}」？" + Environment.NewLine + Environment.NewLine +
                        "只会从 loginusers.vdf 里删掉这一条（先备份到 backup\\），" + Environment.NewLine +
                        "不会删除云存档、成就或已安装的游戏。",
                        "忘记账号", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    return;

                var (ok, message) = AccountsExtra.Forget(acc.SteamId);
                Toast.Show(message, ok ? "ok" : "error", 7000);
                if (ok) reload();
            }
            catch (Exception ex)
            {
                App.LogError(ex, "MinePage.ForgetAccount");
                Toast.Show("删除失败：" + ex.Message, "error", 6000);
            }
        };

        return btn;
    }
}

/// <summary>「添加账号」对话框：只登记名字，真正的登录仍在 Steam 客户端完成。</summary>
public class AddAccountDialog : Window
{
    public string AccountName { get; private set; } = "";
    public string PersonaName { get; private set; } = "";

    public AddAccountDialog()
    {
        Title = "添加账号";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = (Brush)Application.Current.Resources["PanelBg"];

        var root = new StackPanel { Margin = new Thickness(18) };

        root.Children.Add(new TextBlock
        {
            Text = "登记一个账号",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["TextPrimary"]
        });
        root.Children.Add(new TextBlock
        {
            Text = "本程序不能替你伪造 Steam 的登录记录。这里只是先记下账号名；" +
                   "第一次登录请在 Steam 客户端完成一次，之后它会自动出现在正式列表并可直接切换。",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextSecondary"],
            Margin = new Thickness(0, 6, 0, 0)
        });

        var account = new TextBox
        {
            Height = 32,
            Margin = new Thickness(0, 12, 0, 0),
            Style = (Style)Application.Current.Resources["SearchBox"],
            ToolTip = "Steam 登录名（不是昵称）"
        };
        root.Children.Add(Label("Steam 登录名"));
        root.Children.Add(account);

        var persona = new TextBox
        {
            Height = 32,
            Margin = new Thickness(0, 6, 0, 0),
            Style = (Style)Application.Current.Resources["SearchBox"],
            ToolTip = "可留空"
        };
        root.Children.Add(Label("昵称（可留空）"));
        root.Children.Add(persona);

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };

        var cancel = new Button
        {
            Content = "取消",
            Style = (Style)Application.Current.Resources["GhostButton"],
            MinWidth = 76,
            Margin = new Thickness(0, 0, 8, 0)
        };
        cancel.Click += (_, _) => Close();

        var ok = new Button
        {
            Content = "登记",
            Style = (Style)Application.Current.Resources["PrimaryButton"],
            MinWidth = 76
        };
        ok.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(account.Text) || account.Text.Trim().Length < 2)
            {
                MessageBox.Show("请填 Steam 登录名。", "添加账号");
                return;
            }
            AccountName = account.Text.Trim();
            PersonaName = persona.Text.Trim();
            DialogResult = true;
            Close();
        };

        row.Children.Add(cancel);
        row.Children.Add(ok);
        root.Children.Add(row);

        Content = root;
        Loaded += (_, _) => account.Focus();
    }

    private TextBlock Label(string text) => new()
    {
        Text = text,
        FontSize = 11,
        Foreground = (Brush)Application.Current.Resources["TextSecondary"],
        Margin = new Thickness(0, 10, 0, 0)
    };
}
