using System.IO;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace SteamHelper;

/// <summary>
/// Steam 的「注册表路径当前不可写」：steamwebhelper 这类受限令牌进程只能拿到 NT AUTHORITY\RESTRICTED 的权限，
/// 而这个键上通常只给了 RESTRICTED 只读。修法是把 Steam 键的属主改回当前用户，并给 RESTRICTED 可写。
/// </summary>
public static class RegistryFix
{
    private static readonly string[] SeedKeys =
    {
        @"Software\Valve",
        @"Software\Valve\Steam",
    };

    private static IEnumerable<string> AllKeys()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var seed in SeedKeys)
        {
            using var root = Registry.CurrentUser.OpenSubKey(seed);
            if (root == null) continue;
            if (seen.Add(seed)) yield return seed;

            foreach (var sub in Enumerate(root, seed))
            {
                if (seen.Add(sub)) yield return sub;
            }
        }
    }

    private static IEnumerable<string> Enumerate(RegistryKey key, string path)
    {
        string[] names;
        try { names = key.GetSubKeyNames(); }
        catch { yield break; }

        foreach (var name in names)
        {
            var childPath = path + "\\" + name;
            yield return childPath;
            RegistryKey? child = null;
            try { child = key.OpenSubKey(name); }
            catch { /* 打不开就跳过 */ }
            if (child == null) continue;
            foreach (var deeper in Enumerate(child, childPath)) yield return deeper;
            child.Dispose();
        }
    }

    /// <summary>机器级（HKLM）的 Valve 键：Steam 只在机器级写 InstallPath，受限令牌同样需要可写。</summary>
    private static readonly string[] MachineKeys =
    {
        @"SOFTWARE\Valve",
        @"SOFTWARE\Valve\Steam",
        @"SOFTWARE\WOW6432Node\Valve",
        @"SOFTWARE\WOW6432Node\Valve\Steam",
    };

    /// <summary>机器级键里可写的那些（只返回真的存在且能开到写权限的）。</summary>
    private static IEnumerable<string> MachineWritable()
    {
        foreach (var path in MachineKeys)
        {
            RegistryKey? probe = null;
            try { probe = Registry.LocalMachine.OpenSubKey(path, false); }
            catch { }
            if (probe == null) continue;
            probe.Dispose();
            yield return path;
        }
    }

    /// <summary>在提权进程里执行；返回 0 表示全部成功。</summary>
    public static int Apply()
    {
        var user = WindowsIdentity.GetCurrent().User;
        if (user == null) return 2;

        var restricted = new SecurityIdentifier("S-1-5-12");                             // NT AUTHORITY\RESTRICTED
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);      // BUILTIN\Users
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);      // SYSTEM

        var elevated = false;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { }

        var log = new System.Text.StringBuilder();
        log.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] RegistryFix");
        log.AppendLine($"  身份 {WindowsIdentity.GetCurrent().Name}，管理员 {(elevated ? "是" : "否")}");

        var failed = 0;

        void Fix(RegistryKey hive, string path, string label)
        {
            try
            {
                using var key = hive.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree,
                    RegistryRights.ChangePermissions | RegistryRights.TakeOwnership |
                    RegistryRights.ReadPermissions | RegistryRights.SetValue);
                if (key == null)
                {
                    log.AppendLine($"  跳过（打不开）{label} {path}");
                    return;
                }

                var acl = key.GetAccessControl(AccessControlSections.All);
                acl.SetOwner(user);
                // 关掉"保护"并且不保留旧的显式规则：顺手把以前留下的 Deny 一起清掉
                acl.SetAccessRuleProtection(false, false);

                foreach (var sid in new[] { user, users, system, restricted })
                {
                    acl.AddAccessRule(new RegistryAccessRule(sid, RegistryRights.FullControl,
                        InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
                }

                key.SetAccessControl(acl);
                log.AppendLine($"  修好 {label} {path}");
            }
            catch (Exception ex)
            {
                failed++;
                log.AppendLine($"  失败 {label} {path}：{ex.GetType().Name} {ex.Message}");
            }
        }

        // 当前用户（steamwebhelper 用受限令牌写的就是这里）
        foreach (var path in AllKeys().ToList()) Fix(Registry.CurrentUser, path, "HKCU");

        // 机器级（Steam 的 InstallPath 在 HKLM，没有管理员改不了）
        foreach (var path in MachineKeys) Fix(Registry.LocalMachine, path, "HKLM");

        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            File.AppendAllText(Path.Combine(AppPaths.Root, "registry-fix.log"), log.ToString(), System.Text.Encoding.UTF8);
        }
        catch { }

        return failed == 0 ? 0 : 1;
    }

    public static bool IsWritable()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam", true);
            if (key == null) return false;
            key.SetValue("SH_WriteProbe", 1, RegistryValueKind.DWord);
            key.DeleteValue("SH_WriteProbe", false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool RestrictedCanWrite()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam", false);
            if (key == null) return false;
            var acl = key.GetAccessControl(AccessControlSections.Access);
            foreach (RegistryAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType != AccessControlType.Allow) continue;
                if (rule.IdentityReference.Value != "S-1-5-12") continue;   // NT AUTHORITY\RESTRICTED
                if (rule.RegistryRights.HasFlag(RegistryRights.SetValue) || rule.RegistryRights == RegistryRights.FullControl)
                    return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    public static string Diagnosis()
    {
        var restricted = RestrictedCanWrite();
        if (restricted) return "正常：NT AUTHORITY\\RESTRICTED 已可写，steamwebhelper 不会再报这个错。";

        var writable = IsWritable();
        return writable
            ? "有问题：当前用户可写，但 NT AUTHORITY\\RESTRICTED 只有只读 —— steamwebhelper 会报「注册表路径不可写」。"
            : "有问题：Steam 注册表键权限异常。";
    }

    public static int ApplyElevated()
    {
        try
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("拿不到自身路径");
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = "--registry-fix",
                UseShellExecute = true,
                Verb = "runas"
            });
            if (p == null) return -1;

            // 必须带超时：用户把 UAC 弹窗晾在后台时，过去这里会永远等下去，
            // 「一键修复」按钮一直灰着、await 永不返回（Hosts.cs 早就有 90 秒的正确写法）。
            if (!p.WaitForExit(120_000))
            {
                try { p.Kill(); } catch { }
                return -2;   // -2 = 等太久，调用方显示「UAC 没有确认，已放弃」
            }
            return p.ExitCode;
        }
        catch
        {
            return -1;
        }
    }
}
