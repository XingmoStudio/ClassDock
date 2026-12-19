using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;
using System.Runtime.InteropServices;
using Windows.Graphics;
using WinRT.Interop;

namespace ClassDock;

/// <summary>
/// 启动闪屏：应用图标 + 名称 + 进度条。
/// 由 App 在创建侧边栏之前显示，主窗口就绪后淡出关闭。
/// </summary>
public sealed partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
        IntPtr hwnd = WindowNative.GetWindowHandle(this);

        // 与面板窗口一致：真透明窗口，圆角由 XAML 卡片自绘
        DwmGlass.Enable(hwnd);
        DwmGlass.DisableBorder(hwnd);
        AppTheme.Apply(Root);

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

        // 主屏居中：窗口尺寸按 DPI 缩放，避免高缩放下内容被裁切
        double scale = GetDpiForWindow(hwnd) / 96.0;
        int width = (int)(440 * scale);
        int height = (int)(264 * scale);
        var workArea = DisplayArea.Primary.WorkArea;
        AppWindow.MoveAndResize(new RectInt32(
            workArea.X + (workArea.Width - width) / 2,
            workArea.Y + (workArea.Height - height) / 2,
            width,
            height));

        Root.Loaded += (_, _) => PlayFadeIn();
        Closed += (_, _) => AppTheme.Unapply(Root);
    }

    /// <summary>更新进度条下方的状态文字。</summary>
    public void SetStatus(string text) => StatusText.Text = text;

    /// <summary>把进度条平滑推到目标值，动画结束后返回。</summary>
    public Task AnimateProgressAsync(double to, int milliseconds)
    {
        var storyboard = new Storyboard();
        var animation = new DoubleAnimation
        {
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(milliseconds)),
            // Value 影响布局，属于依赖动画
            EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, LoadBar);
        Storyboard.SetTargetProperty(animation, "Value");
        storyboard.Children.Add(animation);

        var completion = new TaskCompletionSource();
        storyboard.Completed += (_, _) => completion.TrySetResult();
        storyboard.Begin();
        return completion.Task;
    }

    /// <summary>卡片淡出后关闭窗口。</summary>
    public async Task CloseAnimatedAsync()
    {
        var storyboard = new Storyboard();
        var animation = new DoubleAnimation
        {
            To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(180))
        };
        Storyboard.SetTarget(animation, Card);
        Storyboard.SetTargetProperty(animation, "Opacity");
        storyboard.Children.Add(animation);

        var completion = new TaskCompletionSource();
        storyboard.Completed += (_, _) => completion.TrySetResult();
        storyboard.Begin();

        await completion.Task;
        Close();
    }

    /// <summary>窗口出现时卡片淡入。</summary>
    private void PlayFadeIn()
    {
        var storyboard = new Storyboard();
        var animation = new DoubleAnimation
        {
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(220)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, Card);
        Storyboard.SetTargetProperty(animation, "Opacity");
        storyboard.Children.Add(animation);
        storyboard.Begin();
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
