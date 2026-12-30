using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace ClassDock;

/// <summary>
/// 调试启动选项小窗：启动器菜单直接进入调试模式时用来补问选项。
/// 独立成窗而不是在主窗口上弹 ContentDialog，避免侧边栏隐藏时没有 XamlRoot。
/// </summary>
public sealed partial class DebugOptionsWindow : Window
{
    private readonly TaskCompletionSource<DebugStartupOptions?> _result = new();

    /// <summary>用户选择结果；直接关闭窗口等同「跳过」（返回 null）。</summary>
    public Task<DebugStartupOptions?> Result => _result.Task;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    public DebugOptionsWindow()
    {
        InitializeComponent();
        App.ApplyWindowIcon(AppWindow);
        AppTheme.Apply(Root);
        Closed += OnClosed;

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        double scale = GetDpiForWindow(hwnd) / 96.0;
        if (scale <= 0) scale = 1;
        int width = (int)(520 * scale), height = (int)(430 * scale);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
        var workArea = Microsoft.UI.Windowing.DisplayArea.Primary.WorkArea;
        AppWindow.Move(new Windows.Graphics.PointInt32(
            workArea.X + (workArea.Width - width) / 2,
            workArea.Y + (workArea.Height - height) / 2));
    }

    private void OnApplyClick(object sender, RoutedEventArgs e)
    {
        _result.TrySetResult(new DebugStartupOptions
        {
            Diagnostics = DiagnosticsCheck.IsChecked == true,
            ShellLog = ShellLogCheck.IsChecked == true,
            FetchSymbols = SymbolsCheck.IsChecked == true
        });
        Close();
    }

    private void OnSkipClick(object sender, RoutedEventArgs e)
    {
        _result.TrySetResult(null);
        Close();
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        AppTheme.Unapply(Root);
        _result.TrySetResult(null);
    }
}
