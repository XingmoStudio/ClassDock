using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using WinRT.Interop;

namespace ClassDock;

/// <summary>
/// 自由截取画布：全屏定格快照整体变灰，按住左键/手指沿目标轮廓拖动，套索内恢复原始亮度。
/// 松手后套索旁出现小面板：绿色对勾确认裁剪，红色叉号放弃本次套索重新框选；
/// 右键直接放弃整次截取。
/// </summary>
public sealed partial class FreeCaptureWindow : Window
{
    private const double MinSizeDip = 8;
    private const double MinPointGapDip = 1.5;

    private readonly WriteableBitmap _snapshot;
    private readonly TaskCompletionSource<WriteableBitmap?> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<Point> _points = [];

    private bool _dragging;
    private uint _pointerId;
    private Rect _bounds;

    public FreeCaptureWindow(WriteableBitmap snapshot, bool exitOnLeft = false)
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

        // 布局完成后才能拿到实际尺寸，此时把整屏铺成均匀的变灰层
        Root.Loaded += (_, _) => RefreshLasso(closeStroke: false);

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

    /// <summary>确认后在当前画布上询问保存还是插入轻白板，背景保留为定格画面。</summary>
    public Task<CaptureChoice> AskAsync()
    {
        ActionBar.Visibility = Visibility.Collapsed;
        return CaptureDialog.AskAsync(Root.XamlRoot);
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
        _points.Clear();
        _points.Add(ClampToCanvas(point.Position));
        ActionBar.Visibility = Visibility.Collapsed;
        LassoPath.Visibility = Visibility.Collapsed;
        SizeTag.Visibility = Visibility.Collapsed;
        RefreshLasso(closeStroke: false);
        Root.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || e.Pointer.PointerId != _pointerId) return;

        var position = e.GetCurrentPoint(Root).Position;
        var last = _points[^1];
        if (Math.Abs(position.X - last.X) + Math.Abs(position.Y - last.Y) < MinPointGapDip) return;

        _points.Add(ClampToCanvas(position));
        RefreshLasso(closeStroke: false);
        LassoPath.Visibility = Visibility.Visible;
        UpdateBounds();
        e.Handled = true;
    }

    /// <summary>把采样点夹进画布范围：指针拖出屏幕外时坐标会越界，否则会被裁到左上角。</summary>
    private Point ClampToCanvas(Point position) => new(
        Math.Clamp(position.X, 0, Root.ActualWidth),
        Math.Clamp(position.Y, 0, Root.ActualHeight));

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || e.Pointer.PointerId != _pointerId) return;
        _dragging = false;
        Root.ReleasePointerCapture(e.Pointer);
        e.Handled = true;

        // 点数太少或外接框过小时视为误操作，回到待套索状态
        if (_points.Count < 3 || _bounds.Width < MinSizeDip || _bounds.Height < MinSizeDip)
        {
            ClearLasso();
            return;
        }

        RefreshLasso(closeStroke: true);
        ShowActionBar();
    }

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e) => _dragging = false;

    /// <summary>重建套索描边与变灰层孔洞；不足三个点时整屏只是均匀变灰。</summary>
    private void RefreshLasso(bool closeStroke)
    {
        LassoPath.Data = _points.Count >= 2 ? BuildGeometry(closeStroke) : null;

        var dim = new GeometryGroup { FillRule = FillRule.EvenOdd };
        dim.Children.Add(new RectangleGeometry
        {
            Rect = new Rect(0, 0, Root.ActualWidth, Root.ActualHeight)
        });
        if (_points.Count >= 3) dim.Children.Add(BuildGeometry(close: true));
        DimPath.Data = dim;
    }

    /// <summary>把采样点连成路径；填充会隐式闭合，描边按传入值决定是否首尾相连。</summary>
    private PathGeometry BuildGeometry(bool close)
    {
        var figure = new PathFigure
        {
            StartPoint = _points[0],
            IsClosed = close,
            IsFilled = true
        };
        var segment = new PolyLineSegment();
        for (int i = 1; i < _points.Count; i++) segment.Points.Add(_points[i]);
        figure.Segments.Add(segment);

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }

    /// <summary>更新外接框与尺寸提示。</summary>
    private void UpdateBounds()
    {
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var p in _points)
        {
            minX = Math.Min(minX, p.X);
            minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X);
            maxY = Math.Max(maxY, p.Y);
        }
        _bounds = new Rect(minX, minY, maxX - minX, maxY - minY);

        double scale = Root.XamlRoot?.RasterizationScale ?? 1;
        SizeText.Text = $"{(int)Math.Round(_bounds.Width * scale)} × {(int)Math.Round(_bounds.Height * scale)}";
        SizeTag.Visibility = Visibility.Visible;
        SizeTag.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var tagSize = SizeTag.DesiredSize;

        double tagX = Math.Clamp(_bounds.Right - tagSize.Width, 0, Math.Max(0, Root.ActualWidth - tagSize.Width));
        double tagY = _bounds.Bottom + 6;
        if (tagY + tagSize.Height > Root.ActualHeight) tagY = _bounds.Bottom - tagSize.Height - 6;
        Canvas.SetLeft(SizeTag, tagX);
        Canvas.SetTop(SizeTag, tagY);
    }

    /// <summary>把确定/放弃面板摆到套索外接框外侧，空间不足时换到另一侧。</summary>
    private void ShowActionBar()
    {
        ActionBar.Visibility = Visibility.Visible;
        ActionBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = ActionBar.DesiredSize;

        double y = _bounds.Bottom + 8;
        if (y + size.Height > Root.ActualHeight) y = _bounds.Top - size.Height - 8;
        if (y < 0) y = Math.Max(0, Root.ActualHeight - size.Height);

        double x = Math.Clamp(_bounds.Right - size.Width, 0, Math.Max(0, Root.ActualWidth - size.Width));
        ActionBar.Margin = new Thickness(x, y, 0, 0);
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        double scale = Root.XamlRoot?.RasterizationScale ?? 1;
        var polygon = new List<Point>(_points.Count);
        foreach (var p in _points) polygon.Add(new Point(p.X * scale, p.Y * scale));

        // 只回传结果，不关窗：调用方随后在本画布上弹保存询问，背景仍是定格画面
        _completion.TrySetResult(ScreenSnapshot.CropFree(_snapshot, polygon));
    }

    private void OnDiscardClick(object sender, RoutedEventArgs e) => ClearLasso();

    /// <summary>整次退出截取，不产生任何结果。</summary>
    private void OnExitClick(object sender, RoutedEventArgs e) => Finish(null);

    private void ClearLasso()
    {
        _points.Clear();
        _bounds = default;
        LassoPath.Visibility = Visibility.Collapsed;
        SizeTag.Visibility = Visibility.Collapsed;
        ActionBar.Visibility = Visibility.Collapsed;
        RefreshLasso(closeStroke: false);
    }

    private void Finish(WriteableBitmap? result)
    {
        _completion.TrySetResult(result);
        Close();
    }
}
