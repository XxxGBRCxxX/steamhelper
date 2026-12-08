using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>
/// 窗口背景特效：无 / 半透明 / 模糊 / 亚克力 / Mica。
/// Win11 用 DWM 的 system backdrop；老系统退回 SetWindowCompositionAttribute。
/// 任何一步失败都只记日志，绝不让窗口起不来。
/// </summary>
public static class WindowEffects
{
    public static readonly (string Key, string Label)[] Options =
    {
        ("None", "无"),
        ("Transparent", "半透明"),
        ("Blur", "模糊"),
        ("Acrylic", "亚克力模糊"),
        ("Mica", "Mica（Win11 材质）"),
    };

    // ── DWM system backdrop（Win11 22H2+）──
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_MICA_EFFECT = 1029;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    // ── Win10 的毛玻璃 ──
    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public int GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_DISABLED = 0;
    private const int ACCENT_ENABLE_BLURBEHIND = 3;
    private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

    /// <summary>把当前设置里的背景特效应用到窗口。</summary>
    public static void Apply(Window? window)
    {
        if (window == null) return;
        var effect = App.Settings.Data.BackgroundEffect ?? "None";
        Apply(window, effect);
    }

    public static void Apply(Window window, string effect)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
            {
                // 窗口句柄还没生成：等它 SourceInitialized 之后再来一次
                window.SourceInitialized += (_, _) => Apply(window, effect);
                return;
            }

            var dark = ThemeManager.IsDarkNow ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            switch (effect)
            {
                case "Mica":
                    SetBackdrop(hwnd, 2);      // DWMSBT_MAINWINDOW
                    SetAccent(hwnd, ACCENT_DISABLED, 0);
                    window.Background = Brushes.Transparent;
                    break;

                case "Acrylic":
                    SetBackdrop(hwnd, 3);      // DWMSBT_TRANSIENTWINDOW
                    SetAccent(hwnd, ACCENT_ENABLE_ACRYLICBLURBEHIND, unchecked((int)0x99FFFFFF));
                    break;

                case "Blur":
                    SetBackdrop(hwnd, 0);
                    SetAccent(hwnd, ACCENT_ENABLE_BLURBEHIND, unchecked((int)0x66FFFFFF));
                    break;

                case "Transparent":
                    SetBackdrop(hwnd, 0);
                    SetAccent(hwnd, ACCENT_DISABLED, 0);
                    window.Background = new SolidColorBrush(Color.FromArgb(150, 16, 20, 28));
                    break;

                default:
                    SetBackdrop(hwnd, 1);      // DWMSBT_NONE
                    SetAccent(hwnd, ACCENT_DISABLED, 0);
                    window.Background = (Brush)Application.Current.Resources["AppBg"];
                    break;
            }

            App.Note("背景特效：" + effect);
        }
        catch (Exception ex) { App.LogError(ex, "WindowEffects.Apply"); }
    }

    private static void SetBackdrop(IntPtr hwnd, int type)
    {
        try { DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref type, sizeof(int)); } catch { }
    }

    private static void SetAccent(IntPtr hwnd, int state, int gradientColor)
    {
        try
        {
            var policy = new AccentPolicy
            {
                AccentState = state,
                AccentFlags = 2,
                GradientColor = unchecked((int)gradientColor)
            };

            var size = Marshal.SizeOf<AccentPolicy>();
            var ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(policy, ptr, false);
                var data = new WindowCompositionAttributeData
                {
                    Attribute = WCA_ACCENT_POLICY,
                    Data = ptr,
                    SizeOfData = size
                };
                SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
        catch { }
    }
}
