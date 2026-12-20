using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using WinRT.Interop;

namespace ClassDock;

/// <summary>
/// 矩形截取画布：全屏定格快照整体变灰，左键/手指按下后拖动框选，选框内恢复原始亮度。
/// 松手后选框旁出现小面板：绿色对勾确认裁剪，红色叉号放弃本次选框重新框选；
/// 右键直接放弃整次截取。
/// </summary>
public sealed partial class RectCaptureWindow : Window
{
    private const double MinSizeDip = 8;

    private readonly WriteableBitmap _snapshot;
    private readonly TaskCompletionSource<WriteableBitmap?> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private bool _dragging;
    private uint _pointerId;
    private Point _origin;
    private Rect _selection;

    public RectCaptureWindow(WriteableBitmap snapshot, bool exitOnLeft = false)
    {
        InitializeComponent();
        _snapshot = snapshot;
        AppTheme.Apply(Root);

        // 退出按钮放在唤起侧边栏的同侧底角
        ExitButton.HorizontalAlignment = exitOnLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        ExitButton.Margin = exitOnLeft ? new Thickness(24, 0, 0, 24) : new Thickness(0, 0, 24, 24);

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
        AppWindow.MoveAndResize(DisplayArea.Primary.OuterBounds);

        BaseImage.Source = snapshot;
        CleanImage.Source = snapshot;

        Root.PointerPressed += OnPointerPressed;
        Root.PointerMoved += OnPointerMoved;
        Root.PointerReleased += OnPointerReleased;
        Root.PointerCaptureLost += OnPointerCaptureLost;

        Closed += (_, _) =>
        {
            // 任何关闭方式都要放行等待方，避免调用方永久挂起
            _completion.TrySetResult(null);
            AppTheme.Unapply(Root);
        };
    }

    /// <summary>显示截取画布并等待结果：确认返回裁剪后的位图，放弃返回 null。</summary>
    public Task<WriteableBitmap?> ShowAsync()
    {
        Activate();
        return _completion.Task;
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Root);
        // 右键放弃整次截取
        if (point.Properties.IsRightButtonPressed)
        {
            Finish(null);
            return;
        }
        if (point.PointerDeviceType == PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed) return;
        if (_dragging) return;

        _dragging = true;
        _pointerId = e.Pointer.PointerId;
        _origin = point.Position;
        ActionBar.Visibility = Visibility.Collapsed;
        _selection = new Rect(_origin, _origin);
        ApplySelectionVisuals();
        Root.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || e.Pointer.PointerId != _pointerId) return;
        UpdateSelection(new Rect(_origin, e.GetCurrentPoint(Root).Position));
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || e.Pointer.PointerId != _pointerId) return;
        _dragging = false;
        Root.ReleasePointerCapture(e.Pointer);
        e.Handled = true;

        if (_selection.Width < MinSizeDip || _selection.Height < MinSizeDip)
        {
            ClearSelection();
            return;
        }
        ShowActionBar();
    }

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e) => _dragging = false;

    /// <summary>按拖拽起止点算出选框并夹紧到窗口内。</summary>
    private void UpdateSelection(Rect raw)
    {
        double left = Math.Clamp(Math.Min(raw.X, raw.Right), 0, Root.ActualWidth);
        double top = Math.Clamp(Math.Min(raw.Y, raw.Bottom), 0, Root.ActualHeight);
        double right = Math.Clamp(Math.Max(raw.X, raw.Right), 0, Root.ActualWidth);
        double bottom = Math.Clamp(Math.Max(raw.Y, raw.Bottom), 0, Root.ActualHeight);
        _selection = new Rect(left, top, right - left, bottom - top);
        ApplySelectionVisuals();
    }

    /// <summary>同步选框边框、放亮区域与尺寸提示。</summary>
    private void ApplySelectionVisuals()
    {
        bool has = _selection.Width > 0 && _selection.Height > 0;
        SelectionBorder.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        CleanImage.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        if (!has)
        {
            SizeTag.Visibility = Visibility.Collapsed;
            return;
        }

        SelectionBorder.Width = _selection.Width;
        SelectionBorder.Height = _selection.Height;
        Canvas.SetLeft(SelectionBorder, _selection.X);
        Canvas.SetTop(SelectionBorder, _selection.Y);
        CleanClip.Rect = _selection;

        double scale = Root.XamlRoot?.RasterizationScale ?? 1;
        SizeText.Text = $"{(int)Math.Round(_selection.Width * scale)} × {(int)Math.Round(_selection.Height * scale)}";
        SizeTag.Visibility = Visibility.Visible;
        SizeTag.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var tagSize = SizeTag.DesiredSize;

        double tagX = Math.Clamp(_selection.Right - tagSize.Width, 0, Math.Max(0, Root.ActualWidth - tagSize.Width));
        double tagY = _selection.Bottom + 6;
        if (tagY + tagSize.Height > Root.ActualHeight) tagY = _selection.Bottom - tagSize.Height - 6;
        Canvas.SetLeft(SizeTag, tagX);
        Canvas.SetTop(SizeTag, tagY);
    }

    /// <summary>把确定/放弃面板摆到选框外侧，空间不足时换到另一侧。</summary>
    private void ShowActionBar()
    {
        ActionBar.Visibility = Visibility.Visible;
        ActionBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = ActionBar.DesiredSize;

        double y = _selection.Bottom + 8;
        if (y + size.Height > Root.ActualHeight) y = _selection.Top - size.Height - 8;
        if (y < 0) y = Math.Max(0, Root.ActualHeight - size.Height);

        double x = Math.Clamp(_selection.Right - size.Width, 0, Math.Max(0, Root.ActualWidth - size.Width));
        ActionBar.Margin = new Thickness(x, y, 0, 0);
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        double scale = Root.XamlRoot?.RasterizationScale ?? 1;
        int x = (int)Math.Round(_selection.X * scale);
        int y = (int)Math.Round(_selection.Y * scale);
        int width = (int)Math.Round(_selection.Width * scale);
        int height = (int)Math.Round(_selection.Height * scale);
        // 只回传结果，不关窗：调用方随后在本画布上弹保存询问，背景仍是定格画面
        _completion.TrySetResult(ScreenSnapshot.Crop(_snapshot, x, y, width, height));
    }

    private void OnDiscardClick(object sender, RoutedEventArgs e) => ClearSelection();

    /// <summary>整次退出截取，不产生任何结果。</summary>
    private void OnExitClick(object sender, RoutedEventArgs e) => Finish(null);

    private void ClearSelection()
    {
        _selection = default;
        SelectionBorder.Visibility = Visibility.Collapsed;
        CleanImage.Visibility = Visibility.Collapsed;
        SizeTag.Visibility = Visibility.Collapsed;
        ActionBar.Visibility = Visibility.Collapsed;
    }

    /// <summary>确认后在当前画布上询问保存还是插入轻白板，背景保留为定格画面。</summary>
    public Task<CaptureChoice> AskAsync()
    {
        ActionBar.Visibility = Visibility.Collapsed;
        return CaptureDialog.AskAsync(Root.XamlRoot);
    }

    private void Finish(WriteableBitmap? result)
    {
        _completion.TrySetResult(result);
        Close();
    }
}
