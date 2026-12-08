using System.Drawing;
using System.Windows.Forms;

namespace SteamHelperSetup;

internal sealed class InstallerForm : Form
{
    private readonly CheckBox _desktop = new() { Text = "创建桌面快捷方式", Checked = true, AutoSize = true };
    private readonly CheckBox _startMenu = new() { Text = "创建开始菜单快捷方式", Checked = true, AutoSize = true };
    private readonly CheckBox _autoStart = new() { Text = "开机自动启动", Checked = false, AutoSize = true };
    private readonly CheckBox _launch = new() { Text = "安装完成后立即运行", Checked = true, AutoSize = true };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100, Value = 0 };
    private readonly Label _status = new() { Text = "准备就绪。", AutoSize = false, Height = 22 };
    private readonly Button _install = new() { Text = "安装", Width = 110, Height = 34 };
    private readonly Button _cancel = new() { Text = "取消", Width = 90, Height = 34, DialogResult = DialogResult.Cancel };
    private readonly TextBox _path = new() { Text = Program.TargetDir, BorderStyle = BorderStyle.FixedSingle, Location = new Point(30, 120), Width = 360 };
    private readonly Button _browse = new() { Text = "浏览…", Width = 72, Height = 26, Location = new Point(396, 119) };

    public InstallerForm()
    {
        Text = "SteamHelper 安装程序";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(500, 410);
        Font = new Font("Microsoft YaHei UI", 9.5f);
        BackColor = Color.FromArgb(247, 248, 251);

        // 已经装过就沿用原来的目录（升级覆盖），并告知会清理旧版本
        var existing = Program.FindExistingInstall();
        if (existing != null)
        {
            _path.Text = existing;
            _desktop.Checked = true;
        }

        var title = new Label
        {
            Text = "SteamHelper",
            Font = new Font("Microsoft YaHei UI", 22f, FontStyle.Bold),
            ForeColor = Color.FromArgb(28, 33, 44),
            AutoSize = true,
            Location = new Point(26, 18)
        };

        var sub = new Label
        {
            Text = "Steam 下载链路修复、库管理、折扣统计与客户端故障修复",
            ForeColor = Color.FromArgb(96, 104, 120),
            AutoSize = true,
            Location = new Point(28, 64)
        };

        var pathLabel = new Label
        {
            Text = "安装位置",
            ForeColor = Color.FromArgb(96, 104, 120),
            AutoSize = true,
            Location = new Point(28, 98)
        };



        var existingHint = new Label
        {
            Text = existing == null
                ? "这是第一次安装。"
                : "检测到已安装：" + existing + "　本次将覆盖升级，旧版本会被清理（不会装出第二份）。",
            ForeColor = existing == null ? Color.FromArgb(120, 128, 144) : Color.FromArgb(190, 120, 40),
            AutoSize = false,
            Size = new Size(442, 34),
            Location = new Point(28, 146)
        };

        _desktop.Location = new Point(32, 184);
        _startMenu.Location = new Point(32, 210);
        _autoStart.Location = new Point(32, 236);
        _launch.Location = new Point(250, 184);

        var tip = new Label
        {
            Text = "安装后是 SteamHelper.exe + 依赖 DLL 的文件夹；不修改游戏文件、不保存 Steam 密码。",
            ForeColor = Color.FromArgb(120, 128, 144),
            AutoSize = false,
            Size = new Size(440, 40),
            Location = new Point(30, 272)
        };

        _progress.Location = new Point(30, 320);
        _progress.Width = 440;
        _progress.Height = 10;

        _status.Location = new Point(30, 336);
        _status.Width = 440;
        _status.ForeColor = Color.FromArgb(96, 104, 120);

        _install.Location = new Point(264, 360);
        _install.BackColor = Color.FromArgb(63, 125, 246);
        _install.ForeColor = Color.White;
        _install.FlatStyle = FlatStyle.Flat;
        _install.FlatAppearance.BorderSize = 0;
        _install.Click += async (_, _) => await InstallAsync();

        _cancel.Location = new Point(382, 360);
        _cancel.FlatStyle = FlatStyle.Flat;

        Controls.AddRange(new Control[]
        {
            title, sub, pathLabel, _path, _browse, existingHint, _desktop, _startMenu, _autoStart, _launch, tip, _progress, _status, _install, _cancel
        });

        // 已装过就给一个卸载入口（以前只能手动删目录）
        if (existing != null)
        {
            var uninstall = new Button
            {
                Text = "卸载…",
                Width = 90,
                Height = 34,
                Location = new Point(166, 360),
                FlatStyle = FlatStyle.Flat
            };
            uninstall.Click += (_, _) =>
            {
                if (MessageBox.Show(this,
                        "卸载 SteamHelper？\n\n会结束正在运行的实例、删除安装目录与快捷方式。\n个人设置与缓存（%APPDATA%\\SteamHelper）默认保留。",
                        "卸载 SteamHelper", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    return;

                var (ok, message) = Program.Uninstall(keepData: true);
                MessageBox.Show(this, message, "SteamHelper", MessageBoxButtons.OK,
                    ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                Close();
            };
            Controls.Add(uninstall);
        }

        _browse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "选择 SteamHelper 安装目录", SelectedPath = _path.Text };
            if (dlg.ShowDialog(this) == DialogResult.OK) _path.Text = Path.Combine(dlg.SelectedPath, "SteamHelper");
        };

        CancelButton = _cancel;
    }

    private async Task InstallAsync()
    {
        _install.Enabled = false;
        _cancel.Enabled = false;
        _status.Text = "正在解压文件…";
        _progress.Value = 20;

        // 覆盖更新：先把正在运行的旧版关掉，否则文件被占用会解压失败
        _status.Text = "正在关闭旧版 SteamHelper…";
        await Task.Run(() => Program.KillRunning());
        _status.Text = "已关闭旧版进程，开始解压…";

        var (ok, message) = await Task.Run(() => Program.ExtractPayload(_path.Text.Trim()));
        if (!ok)
        {
            _progress.Value = 0;
            _status.Text = "安装失败：" + message;
            _install.Enabled = true;
            _cancel.Enabled = true;
            MessageBox.Show(this, "安装失败，已试过这些目录：\n\n" + message, "SteamHelper", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        _progress.Value = 80;

        var notes = new List<string>();

        if (_desktop.Checked)
        {
            var lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "SteamHelper.lnk");
            notes.Add(Program.CreateShortcut(lnk) ? "桌面快捷方式" : "桌面快捷方式（失败）");
        }

        if (_startMenu.Checked)
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs");
            Directory.CreateDirectory(dir);
            notes.Add(Program.CreateShortcut(Path.Combine(dir, "SteamHelper.lnk")) ? "开始菜单" : "开始菜单（失败）");
        }

        if (_autoStart.Checked)
            notes.Add(Program.SetAutoStart(true) ? "开机自启" : "开机自启（失败）");

        _progress.Value = 100;
        _status.Text = "已安装到：" + message + "　" + string.Join(" · ", notes);

        MessageBox.Show(this,
            "安装完成。\n\n位置：" + message + "\n" + (notes.Count > 0 ? string.Join(" · ", notes) : "未创建快捷方式"),
            "SteamHelper", MessageBoxButtons.OK, MessageBoxIcon.Information);

        if (_launch.Checked) Program.Launch();
        Close();
    }
}
