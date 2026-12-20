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

/// <summary>截屏后的保存询问对话框：可直接在任意页面的 XamlRoot 上弹出，背景保持原样。</summary>
internal static class CaptureDialog
{
    /// <summary>在指定 XamlRoot 上询问保存文件还是插入轻白板；异常按取消处理。</summary>
    public static async Task<CaptureChoice> AskAsync(XamlRoot root)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "截屏成功",
            Content = "截图已截取完成，要保存为文件还是插入到轻白板？",
            PrimaryButtonText = "保存文件",
            SecondaryButtonText = "插入到轻白板（即将推出）",
            IsSecondaryButtonEnabled = false,
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary
        };

        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary
                ? CaptureChoice.SaveFile
                : CaptureChoice.Cancel;
        }
        catch (Exception ex)
        {
            AppLogger.Exception(ex);
            return CaptureChoice.Cancel;
        }
    }
}

/// <summary>
/// 整屏截图后的询问宿主：与屏幕等大的透明模态层，只为没有画布的整屏截图提供 XamlRoot，
/// 桌面作为背景保留；矩形/自由截取则直接在自己的画布上弹同一个对话框。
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
        AppWindow.MoveAndResize(DisplayArea.Primary.OuterBounds);

        Root.Loaded += (_, _) => _loaded.TrySetResult();
        Closed += (_, _) =>
        {
            // 未加载完成就被关闭时也要放行等待方，避免 ShowAsync 永久挂起
            _loaded.TrySetResult();
            AppTheme.Unapply(Root);
        };
    }

    /// <summary>显示询问层并等待用户选择；关闭窗口等同于取消。</summary>
    public async Task<CaptureChoice> ShowAsync()
    {
        Activate();
        // XamlRoot 要等窗口完成加载才可用，否则对话框会因缺少宿主而抛异常
        await _loaded.Task;

        var choice = await CaptureDialog.AskAsync(Root.XamlRoot);
        Close();
        return choice;
    }
}
