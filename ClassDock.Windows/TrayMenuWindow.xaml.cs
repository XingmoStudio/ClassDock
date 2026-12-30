using System.Runtime.InteropServices;
using FluentIcons.Common;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.Graphics;
using WinRT.Interop;

namespace ClassDock;

/// <summary>
/// 托盘右键菜单：WinUI 3 风格的无边框浮层，弹出在鼠标位置，
/// 失焦或按 Esc 自动关闭；菜单项执行后先关窗再执行动作。
/// </summary>
public sealed partial class TrayMenuWindow : Window
{
    private readonly Action _openApp;
    private readonly Action _toggleSidebar;
    private readonly Action _openSettings;
    private readonly Action _restart;
    private readonly Action _exit;
    private bool _dismissing;
    private bool _activated;

    public TrayMenuWindow(
        bool sidebarVisible,
        Action openApp,
        Action toggleSidebar,
        Action openSettings,
        Action restart,
        Action exit)
    {
        InitializeComponent();
        _openApp = openApp;
        _toggleSidebar = toggleSidebar;
        _openSettings = openSettings;
        _restart = restart;
        _exit = exit;

        AppTheme.Apply(Root);

        SidebarText.Text = sidebarVisible ? "隐藏侧边栏" : "显示侧边栏";
        SidebarIcon.Symbol = sidebarVisible ? Symbol.EyeOff : Symbol.Eye;

        var hwnd = WindowNative.GetWindowHandle(this);
        DwmGlass.Enable(hwnd);
        DwmGlass.DisableBorder(hwnd);

        var presenter = AppWindow.Presenter as OverlappedPresenter;
        presenter?.SetBorderAndTitleBar(false, false);
        if (presenter is not null)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsResizable = false;
        }
        AppWindow.IsShownInSwitchers = false;

        LayoutAtCursor(hwnd);

        // 点到别处就让菜单消失，避免像原生菜单那样残留在最前面
        Activated += OnActivated;
        Root.KeyDown += OnRootKeyDown;
        Root.Loaded += (_, _) => FirstItem.Focus(FocusState.Programmatic);
        Closed += (_, _) => AppTheme.Unapply(Root);
    }

    /// <summary>按内容测量出的尺寸摆到鼠标位置；下方放不下时改为向上弹出。</summary>
    private void LayoutAtCursor(IntPtr hwnd)
    {
        Root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var desired = Root.DesiredSize;

        double scale = GetDpiForWindow(hwnd) / 96.0;
        if (scale <= 0) scale = 1;
        int width = desired.Width > 0 ? (int)Math.Ceiling(desired.Width * scale) : (int)(212 * scale);
        int height = desired.Height > 0 ? (int)Math.Ceiling(desired.Height * scale) : (int)(250 * scale);

        GetCursorPos(out var cursor);
        var work = DisplayArea.Primary.WorkArea;
        int x = cursor.X;
        int y = cursor.Y;
        if (y + height > work.Y + work.Height) y = cursor.Y - height;

        x = Math.Clamp(x, work.X, Math.Max(work.X, work.X + work.Width - width));
        y = Math.Clamp(y, work.Y, Math.Max(work.Y, work.Y + work.Height - height));
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            _activated = true;
            return;
        }

        // 首次激活前就可能收到失活，此时不能关，否则菜单一弹出就消失
        if (_activated && !_dismissing) Close();
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Escape) return;
        e.Handled = true;
        Close();
    }

    private void OnOpenAppClick(object sender, RoutedEventArgs e) => Run(_openApp);

    private void OnToggleSidebarClick(object sender, RoutedEventArgs e) => Run(_toggleSidebar);

    private void OnSettingsClick(object sender, RoutedEventArgs e) => Run(_openSettings);

    private void OnRestartClick(object sender, RoutedEventArgs e) => Run(_restart);

    private void OnExitClick(object sender, RoutedEventArgs e) => Run(_exit);

    /// <summary>先关闭菜单再执行动作，避免动作里新建的窗口被菜单的置顶抢焦点。</summary>
    private void Run(Action action)
    {
        if (_dismissing) return;
        _dismissing = true;
        Close();
        action();
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }
}
