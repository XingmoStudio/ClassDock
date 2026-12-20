using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;

namespace ClassDock;

/// <summary>截屏完成后的下一步动作。</summary>
public enum CaptureChoice
{
    /// <summary>不保存，直接结束。</summary>
    Cancel,
    /// <summary>弹出保存对话框，把截图写成 PNG。</summary>
    SaveFile
}

/// <summary>
/// 截屏询问窗：Toast 提示成功之后，用 WinUI 3 ContentDialog 询问保存文件还是插入轻白板。
/// 窗口本身是与屏幕等大的透明模态层，只负责给 ContentDialog 提供足够大的 XamlRoot；
/// 侧边栏面板尺寸过小，直接在其中弹对话框会被窗口边界裁切。
/// </summary>
public sealed partial class CapturePromptWindow : Window
{
    private readonly TaskCompletionSource _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public CapturePromptWindow()
    {
        InitializeComponent();
        AppTheme.Apply(Root);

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

        // 铺满主屏：对话框居中，遮罩由 ContentDialog 自带的烟层提供
        var bounds = DisplayArea.Primary.OuterBounds;
        AppWindow.MoveAndResize(bounds);

        Root.Loaded += (_, _) => _loaded.TrySetResult();
        Closed += (_, _) =>
        {
            // 未加载完成就被关闭时也要放行等待方，避免 ShowAsync 永久挂起
            _loaded.TrySetResult();
            AppTheme.Unapply(Root);
        };
    }

    /// <summary>显示询问窗并等待用户选择；关闭窗口等同于取消。</summary>
    public async Task<CaptureChoice> ShowAsync()
    {
        Activate();
        // XamlRoot 要等窗口完成加载才可用，否则对话框会因缺少宿主而抛异常
        await _loaded.Task;

        CaptureChoice choice = CaptureChoice.Cancel;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                Title = "截屏成功",
                Content = "截图已截取完成，要保存为文件还是插入到轻白板？",
                PrimaryButtonText = "保存文件",
                SecondaryButtonText = "插入到轻白板（即将推出）",
                IsSecondaryButtonEnabled = false,
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary) choice = CaptureChoice.SaveFile;
        }
        catch (Exception ex)
        {
            AppLogger.Exception(ex);
        }

        Close();
        return choice;
    }
}
