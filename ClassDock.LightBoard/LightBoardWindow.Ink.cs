using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace ClassDock;

/// <summary>白板笔迹与橡皮内核，算法和设置语义与 AnnotationCanvasWindow 保持一致。</summary>
public sealed partial class LightBoardWindow
{
    private sealed class BoardStroke
    {
        public required Shape Visual { get; init; }
        public List<Point> Points { get; } = [];
        public List<double> HalfWidths { get; } = [];
        public List<double> Speeds { get; } = [];
        public long LastTimestamp { get; set; }
        public required double BaseThickness { get; init; }
        public required PenKind Kind { get; init; }
        public required Color Color { get; init; }
        public ShapeKind Shape { get; init; } = ShapeKind.None;
        public ShapeLineStyle LineStyle { get; init; } = ShapeLineStyle.Solid;
        /// <summary>立体图形的隐藏棱（虚线），与实线轮廓同属一笔。</summary>
        public Shape? HiddenVisual { get; set; }
        public List<Point> HiddenPoints { get; } = [];
        public double MinX, MinY, MaxX, MaxY;
    }

    private sealed class LaserStroke
    {
        public required List<Polyline> Lines { get; init; }
        public List<Point> Points { get; } = [];
    }

    private sealed class EditAction(Action undo, Action redo)
    {
        public void Undo() => undo();
        public void Redo() => redo();
    }

    private sealed class PointerSession
    {
        public required uint PointerId { get; init; }
        public required BoardTool Tool { get; init; }
        public BoardStroke? Current;
        public BoardStroke? ShapeDraft;
        public Point ShapeStart;
        public bool HeightSizing;
        public bool ArcSweeping;
        public bool Selecting;
        // 贴边画线：落在尺规边上的直线草稿
        public bool SnapActive;
        public Point SnapStart;
        public Point SnapEdgeStart;
        public Point SnapEdgeDir;
        public Point SnapOutward;
        public double SnapEdgeLen;
        public BoardStroke? SnapDraft;
        public LaserStroke? Laser;
        public bool Erasing;
        public double EraseRadiusEffective = 12;
        public Point EraseLastPoint;
        public long EraseLastTimestamp;
        public readonly List<BoardStroke> EraseRemoved = [];
        public readonly List<BoardStroke> EraseFragments = [];
        public readonly Dictionary<BoardStroke, int> EraseRemovedIndex = [];
        public readonly Dictionary<BoardStroke, int> EraseFragmentIndex = [];
    }

    private readonly Dictionary<uint, PointerSession> _sessions = [];
    private readonly Dictionary<PointerSession, Viewbox> _eraserGhosts = [];
    private readonly List<LaserStroke> _laserStrokes = [];
    private readonly HashSet<BoardStroke> _softDirty = [];
    private bool _softRenderHooked;
    private double _eraserRadius = 12;
    private static readonly Color LaserCoreColor = Color.FromArgb(0xFF, 0xF4, 0xF4, 0xF4);

    public double LaserFadeDelaySeconds { get; set; } = 1.5;

    // 橡皮模式下隐藏系统光标，由代码绘制的黑板擦视觉代替。
    private const int GWLP_WNDPROC = -4;
    private const int WM_SETCURSOR = 0x0020;
    private const int WM_NCDESTROY = 0x0082;
    private const int HTCLIENT = 1;
    private const int IDC_ARROW = 32512;

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "IDE0052:Remove unread private members", Justification = "原生回调期间需保持委托引用")]
    private WndProcDelegate? _wndProc;
    private IntPtr _oldWndProc;
    private bool _overUiPanel;

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern IntPtr SetWindowLongW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    private static extern IntPtr CallWindowProcW(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursor(IntPtr hCursor);

    [DllImport("user32.dll", EntryPoint = "LoadCursorW")]
    private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);

    private static IntPtr SetWindowProc(IntPtr hWnd, IntPtr proc)
        => IntPtr.Size == 8 ? SetWindowLongPtrW(hWnd, GWLP_WNDPROC, proc) : SetWindowLongW(hWnd, GWLP_WNDPROC, proc);

    private void InstallCursorHook()
    {
        var proc = new WndProcDelegate(CursorWndProc);
        _oldWndProc = SetWindowProc(Hwnd, Marshal.GetFunctionPointerForDelegate(proc));
        if (_oldWndProc != IntPtr.Zero) _wndProc = proc;
    }

    private IntPtr CursorWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_SETCURSOR)
        {
            if (((long)lParam & 0xFFFF) == HTCLIENT && _tool == BoardTool.Eraser && !_overUiPanel)
            {
                SetCursor(IntPtr.Zero);
                return 1;
            }
        }
        else if (msg == WM_NCDESTROY)
        {
            var result = CallWindowProcW(_oldWndProc, hWnd, msg, wParam, lParam);
            if (_oldWndProc != IntPtr.Zero) SetWindowProc(hWnd, _oldWndProc);
            _wndProc = null;
            return result;
        }
        return CallWindowProcW(_oldWndProc, hWnd, msg, wParam, lParam);
    }

    private static void RestoreSystemCursor() => SetCursor(LoadCursorW(IntPtr.Zero, (IntPtr)IDC_ARROW));

    private double EraserVisualSize(PointerSession? session)
        => Math.Max(24, (session is { Erasing: true } ? session.EraseRadiusEffective : _eraserRadius) * 2 + 8);

    private void UpdateEraserVisual(Point position, object? source, PointerSession? session = null)
    {
        if (_tool != BoardTool.Eraser || IsOverUiPanel(source))
        {
            HideEraserVisual(session);
            return;
        }

        double size = EraserVisualSize(session);
        var visual = session is null ? EraserVisual : GetEraserGhost(session);
        visual.Width = size;
        visual.Height = size;
        Canvas.SetLeft(visual, position.X - size / 2);
        Canvas.SetTop(visual, position.Y - size / 2);
        visual.Visibility = Visibility.Visible;
    }

    private Viewbox GetEraserGhost(PointerSession session)
    {
        if (_eraserGhosts.TryGetValue(session, out var ghost)) return ghost;
        ghost = CreateEraserVisual();
        _eraserGhosts[session] = ghost;
        EraserLayer.Children.Add(ghost);
        return ghost;
    }

    private static Viewbox CreateEraserVisual()
    {
        var brush = new SolidColorBrush(Color.FromArgb(0xFF, 0xC3, 0xC3, 0xC3));
        var grid = new Grid { Width = 40, Height = 40 };
        grid.Children.Add(new Ellipse
        {
            Width = 38,
            Height = 38,
            Fill = new SolidColorBrush(Colors.White),
            Stroke = brush,
            StrokeThickness = 1.2
        });
        grid.Children.Add(CreateEraserBar(brush, new Thickness(0, 0, 8.8, 0)));
        grid.Children.Add(CreateEraserBar(brush, new Thickness(8.8, 0, 0, 0)));
        return new Viewbox { Width = 40, Height = 40, Child = grid };
    }

    private static Rectangle CreateEraserBar(Brush brush, Thickness margin) => new()
    {
        Width = 1.4,
        Height = 19,
        Margin = margin,
        RadiusX = 0.7,
        RadiusY = 0.7,
        Fill = brush,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    private void HideEraserVisual(PointerSession? session = null)
    {
        if (session is not null)
        {
            if (_eraserGhosts.Remove(session, out var ghost)) EraserLayer.Children.Remove(ghost);
            return;
        }
        EraserVisual.Visibility = Visibility.Collapsed;
    }

    private static bool IsOverUiPanel(object? source)
    {
        var element = source as DependencyObject;
        while (element is not null)
        {
            if (element is FrameworkElement
                {
                    Name: "PenPanel" or "EraserPanel" or "ShapesPanel" or "ToolsPanel" or "ToolBar" or "LeftPageBar"
                        or "RightPageBar" or "PageOverview"
                }) return true;
            element = VisualTreeHelper.GetParent(element);
        }
        return false;
    }

    private void OnEraserClearClick(object sender, RoutedEventArgs e) => ClearAll();

    private bool _syncingEraserAutoSize;

    /// <summary>"自动粗细"开关：复用笔速橡皮设置，批注与白板共用同一份配置。</summary>
    private void OnEraserAutoSizeToggled(object sender, RoutedEventArgs e)
    {
        if (_syncingEraserAutoSize) return;
        AppSettings.SpeedEraser = EraserAutoSizeSwitch.IsOn;
        AppSettings.Save();
    }

    private void OnEraserSizePresetPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }
            || !double.TryParse(tag, out double radius)) return;
        _eraserRadius = radius;
        UpdateEraserSizeVisuals();
        e.Handled = true;
    }

    private double MaxEraserRadius
    {
        get
        {
            double scale = Root.XamlRoot?.RasterizationScale ?? 1;
            double min = Math.Min(AppWindow.Size.Width, AppWindow.Size.Height) / scale;
            return Math.Max(40, min * 0.25);
        }
    }

    private void UpdateEraserSizeVisuals()
    {
        if (EraserSizeLabel is null) return;
        string size = _eraserRadius < 9 ? "小" : _eraserRadius < 16 ? "中" : "大";
        EraserSizeLabel.Text = $"大小 {size}";
        EraserVisual.Width = EraserVisualSize(null);
        EraserVisual.Height = EraserVisualSize(null);
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        HidePageOverview();
        var point = e.GetCurrentPoint(InkLayer);
        var position = point.Position;
        UpdateEraserVisual(position, e.OriginalSource);
        if (!CanStartSession(e) || IsPalmContact(point, e.Pointer.PointerDeviceType)) return;

        if (point.Properties.IsRightButtonPressed)
        {
            ShowActionMenu(position);
            e.Handled = true;
            return;
        }

        // 函数图像等待框选确认：不论当前是哪个工具，这次拖动都按几何草稿处理
        if (_functionPlacementPending && point.Properties.IsLeftButtonPressed)
        {
            InkLayer.CapturePointer(e.Pointer);
            e.Handled = true;
            var pendingSession = new PointerSession
            {
                PointerId = e.Pointer.PointerId,
                Tool = BoardTool.Geometry,
                ShapeStart = position,
                ShapeDraft = BeginShapeDraft(position)
            };
            _sessions[pendingSession.PointerId] = pendingSession;
            return;
        }

        // 选择工具：框选、整体移动/缩放/旋转，图片整体作为一个组件
        if (_tool == BoardTool.Select && point.Properties.IsLeftButtonPressed
            && BeginSelectInteraction(position, e))
        {
            e.Handled = true;
            return;
        }

        // 两步图形必须先把高度确认完；单步图形不阻塞，直接落笔并关闭浮窗
        if (_tool == BoardTool.Geometry && _shapePhase == ShapePhase.Confirm)
        {
            if (_shapePending is { } waiting && IsMultiStepShape(waiting.Shape))
            {
                e.Handled = true;
                return;
            }
            CommitPendingShape();
        }
        // 立体第二步：本次拖动即调高度，松手直接完成
        if (_tool == BoardTool.Geometry && _shapePhase == ShapePhase.SolidHeight)
        {
            InkLayer.CapturePointer(e.Pointer);
            e.Handled = true;
            var heightSession = new PointerSession
            {
                PointerId = e.Pointer.PointerId,
                Tool = BoardTool.Geometry,
                HeightSizing = true
            };
            _sessions[heightSession.PointerId] = heightSession;
            UpdatePendingSolid(position);
            return;
        }

        // 圆弧/扇形第二步：按下开始旋转，松手进入确认
        if (_tool == BoardTool.Geometry && _shapePhase == ShapePhase.ArcSweep)
        {
            InkLayer.CapturePointer(e.Pointer);
            e.Handled = true;
            var sweepSession = new PointerSession
            {
                PointerId = e.Pointer.PointerId,
                Tool = BoardTool.Geometry,
                ArcSweeping = true
            };
            _sessions[sweepSession.PointerId] = sweepSession;
            BeginArcSweep(position);
            return;
        }

        if (!point.Properties.IsLeftButtonPressed
            || _tool is not (BoardTool.Pen or BoardTool.Eraser or BoardTool.Geometry)) return;
        if (!AppSettings.MultiTouchDrawing && _sessions.Count > 0) return;
        if (_sessions.ContainsKey(e.Pointer.PointerId)) return;

        InkLayer.CapturePointer(e.Pointer);
        e.Handled = true;
        var session = new PointerSession { PointerId = e.Pointer.PointerId, Tool = _tool };
        _sessions[session.PointerId] = session;

        if (session.Tool == BoardTool.Geometry)
        {
            session.ShapeStart = position;
            session.ShapeDraft = BeginShapeDraft(position);
        }
        else if (session.Tool == BoardTool.Eraser)
        {
            session.Erasing = true;
            session.EraseRadiusEffective = _eraserRadius;
            session.EraseLastPoint = position;
            session.EraseLastTimestamp = Stopwatch.GetTimestamp();
            EraserVisual.Visibility = Visibility.Collapsed;
            UpdateEraserVisual(position, e.OriginalSource, session);
            EraseAt(session, position);
        }
        else if (_penKind == PenKind.Laser)
        {
            session.Laser = BeginLaserStroke(position);
        }
        else
        {
            session.Current = BeginStroke(position);
        }
    }

    private static bool CanStartSession(PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Touch) return true;
        return AppSettings.InteractionMode != AnnotationInteractionMode.Desktop || AppSettings.MultiTouchDrawing;
    }

    private static bool IsPalmContact(Microsoft.UI.Input.PointerPoint point,
        Microsoft.UI.Input.PointerDeviceType deviceType)
    {
        double threshold = AppSettings.PalmRejectionThreshold;
        if (threshold <= 0 || deviceType != Microsoft.UI.Input.PointerDeviceType.Touch) return false;
        var contact = point.Properties.ContactRect;
        return Math.Max(contact.Width, contact.Height) >= threshold;
    }

    private BoardStroke BeginStroke(Point p)
    {
        var brush = new SolidColorBrush(_penColor);
        Shape visual = _penKind == PenKind.Soft
            ? new Path { Fill = brush, IsHitTestVisible = false }
            : new Polyline
            {
                Stroke = brush,
                StrokeThickness = NominalThickness,
                Opacity = StrokeOpacity,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = _penKind == PenKind.Highlighter ? PenLineCap.Flat : PenLineCap.Round,
                StrokeEndLineCap = _penKind == PenKind.Highlighter ? PenLineCap.Flat : PenLineCap.Round,
                IsHitTestVisible = false
            };

        var stroke = new BoardStroke
        {
            Visual = visual,
            BaseThickness = NominalThickness,
            Kind = _penKind,
            Color = _penColor
        };
        stroke.Points.Add(p);
        stroke.HalfWidths.Add(stroke.BaseThickness / 2 * (stroke.Kind == PenKind.Soft ? 0.6 : 1));
        stroke.Speeds.Add(0.2);
        stroke.LastTimestamp = Stopwatch.GetTimestamp();
        stroke.MinX = stroke.MaxX = p.X;
        stroke.MinY = stroke.MaxY = p.Y;

        if (visual is Polyline line) line.Points.Add(p);
        else RebuildSoftInk(stroke);

        InkLayer.Children.Add(visual);
        _strokes.Add(stroke);
        _redo.Clear();
        _undo.Push(new EditAction(() => DetachStroke(stroke), () => AttachStroke(stroke)));
        UpdateHistoryButtons();
        return stroke;
    }

    private LaserStroke BeginLaserStroke(Point p)
    {
        double ring = NominalThickness;
        var lines = new List<Polyline>
        {
            NewLaserLine(_penColor, ring * 3.4, 0.10),
            NewLaserLine(_penColor, ring * 2.1, 0.24),
            NewLaserLine(_penColor, ring, 1),
            NewLaserLine(LaserCoreColor, ring * 0.42, 1)
        };
        foreach (var line in lines)
        {
            line.Points.Add(p);
            LaserLayer.Children.Add(line);
        }
        var laser = new LaserStroke { Lines = lines };
        laser.Points.Add(p);
        return laser;
    }

    private static Polyline NewLaserLine(Color color, double thickness, double opacity) => new()
    {
        Stroke = new SolidColorBrush(color),
        StrokeThickness = thickness,
        Opacity = opacity,
        StrokeLineJoin = PenLineJoin.Round,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        IsHitTestVisible = false
    };

    private static void AppendLaserPoint(LaserStroke laser, Point p)
    {
        laser.Points.Add(p);
        foreach (var line in laser.Lines) line.Points.Add(p);
    }

    private void FinishLaserStroke(LaserStroke laser)
    {
        if (laser.Points.Count == 1)
        {
            var p = laser.Points[0];
            AppendLaserPoint(laser, new Point(p.X + 0.5, p.Y));
        }
        _laserStrokes.Add(laser);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(0, LaserFadeDelaySeconds)) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!LaserLayer.Children.Contains(laser.Lines[0])) return;
            StartLaserFade(laser);
        };
        timer.Start();
    }

    private void StartLaserFade(LaserStroke laser)
    {
        var storyboard = new Storyboard();
        foreach (var line in laser.Lines)
        {
            var animation = new DoubleAnimation
            {
                To = 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(450)),
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(animation, line);
            Storyboard.SetTargetProperty(animation, "Opacity");
            storyboard.Children.Add(animation);
        }
        storyboard.Completed += (_, _) =>
        {
            foreach (var line in laser.Lines) LaserLayer.Children.Remove(line);
            _laserStrokes.Remove(laser);
        };
        storyboard.Begin();
    }

    private void AppendStrokePoint(BoardStroke stroke, Point p)
    {
        if (stroke.Kind == PenKind.Soft)
        {
            double segment = Distance(p, stroke.Points[^1]);
            long now = Stopwatch.GetTimestamp();
            double dtMs = (now - stroke.LastTimestamp) * 1000.0 / Stopwatch.Frequency;
            stroke.LastTimestamp = now;
            double speed = dtMs > 0.2 ? segment / dtMs : 0.2;
            stroke.Speeds.Add(speed);

            double baseHalf = stroke.BaseThickness / 2;
            double targetHalf = baseHalf * Math.Clamp(1.05 - speed * 0.5, 0.3, 1.05);
            int index = stroke.Points.Count;
            if (index < 3) targetHalf *= 0.6 + index * 0.15;
            double previousHalf = stroke.HalfWidths[^1];
            double maxStep = baseHalf * 0.15;
            double half = previousHalf * 0.6 + targetHalf * 0.4;
            half = Math.Clamp(half, previousHalf - maxStep, previousHalf + maxStep);
            half = Math.Clamp(half, baseHalf * 0.2, baseHalf * 1.1);
            stroke.HalfWidths.Add(half);
        }

        stroke.Points.Add(p);
        if (p.X < stroke.MinX) stroke.MinX = p.X;
        if (p.X > stroke.MaxX) stroke.MaxX = p.X;
        if (p.Y < stroke.MinY) stroke.MinY = p.Y;
        if (p.Y > stroke.MaxY) stroke.MaxY = p.Y;
        if (stroke.Visual is Polyline line) line.Points.Add(p);
        else MarkSoftInkDirty(stroke);
    }

    private void MarkSoftInkDirty(BoardStroke stroke)
    {
        _softDirty.Add(stroke);
        if (_softRenderHooked) return;
        _softRenderHooked = true;
        CompositionTarget.Rendering += OnSoftInkRender;
    }

    private void OnSoftInkRender(object? sender, object e)
    {
        CompositionTarget.Rendering -= OnSoftInkRender;
        _softRenderHooked = false;
        foreach (var stroke in _softDirty) RebuildSoftInk(stroke);
        _softDirty.Clear();
    }

    private static void RebuildSoftInk(BoardStroke stroke)
    {
        var path = (Path)stroke.Visual;
        var points = stroke.Points;
        var outline = new List<Point>();
        if (points.Count == 1)
        {
            double r = Math.Max(1.2, stroke.HalfWidths[0]);
            var p = points[0];
            outline.Add(new Point(p.X - r, p.Y));
            outline.Add(new Point(p.X, p.Y - r));
            outline.Add(new Point(p.X + r, p.Y));
            outline.Add(new Point(p.X, p.Y + r));
            path.Data = BuildOutlineGeometry(outline);
            return;
        }

        int n = points.Count;
        var left = new List<Point>(n);
        var right = new List<Point>(n);
        for (int i = 0; i < n; i++)
        {
            var prev = points[i > 0 ? i - 1 : 0];
            var next = points[i < n - 1 ? i + 1 : n - 1];
            var normal = Normal(prev, next);
            double half = stroke.HalfWidths[i];
            left.Add(new Point(points[i].X + normal.X * half, points[i].Y + normal.Y * half));
            right.Add(new Point(points[i].X - normal.X * half, points[i].Y - normal.Y * half));
        }

        double startHalf = stroke.HalfWidths[0], endHalf = stroke.HalfWidths[n - 1];
        if (startHalf > 0.6)
        {
            var p0 = points[0];
            var dir = Unit(points[1], points[0]);
            var normal = new Point(-dir.Y, dir.X);
            for (int k = 0; k < 6; k++)
            {
                double angle = Math.PI * k / 6;
                double cx = Math.Cos(angle), sx = Math.Sin(angle);
                outline.Add(new Point(p0.X + normal.X * startHalf * cx + dir.X * startHalf * sx,
                    p0.Y + normal.Y * startHalf * cx + dir.Y * startHalf * sx));
            }
        }
        for (int i = 0; i < n; i++) outline.Add(right[i]);
        if (endHalf > 0.6)
        {
            var pe = points[^1];
            var dir = Unit(points[^2], points[^1]);
            var normal = new Point(-dir.Y, dir.X);
            for (int k = 0; k < 6; k++)
            {
                double angle = Math.PI * k / 6;
                double cx = Math.Cos(angle), sx = Math.Sin(angle);
                outline.Add(new Point(pe.X - normal.X * endHalf * cx + dir.X * endHalf * sx,
                    pe.Y - normal.Y * endHalf * cx + dir.Y * endHalf * sx));
            }
        }
        for (int i = n - 1; i >= 0; i--) outline.Add(left[i]);
        path.Data = BuildOutlineGeometry(outline);
    }

    private static PathGeometry BuildOutlineGeometry(List<Point> outline)
    {
        var figure = new PathFigure { StartPoint = outline[0], IsClosed = true, IsFilled = true };
        var segment = new PolyLineSegment();
        for (int i = 1; i < outline.Count; i++) segment.Points.Add(outline[i]);
        figure.Segments.Add(segment);
        var geometry = new PathGeometry { FillRule = FillRule.Nonzero };
        geometry.Figures.Add(figure);
        return geometry;
    }

    private static Point Unit(Point from, Point to)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        return length < 0.0001 ? new Point(1, 0) : new Point(dx / length, dy / length);
    }

    private static Point Normal(Point a, Point b)
    {
        var dir = Unit(a, b);
        return new Point(-dir.Y, dir.X);
    }

    private static void SmoothHalfWidths(BoardStroke stroke)
    {
        var widths = stroke.HalfWidths;
        if (widths.Count < 3) return;
        for (int pass = 0; pass < 2; pass++)
        {
            var snapshot = new List<double>(widths);
            for (int i = 1; i < widths.Count - 1; i++)
                widths[i] = (snapshot[i - 1] + snapshot[i] * 2 + snapshot[i + 1]) / 4;
        }
    }

    private static void TaperSoftInkEnd(BoardStroke stroke)
    {
        var points = stroke.Points;
        var halfWidths = stroke.HalfWidths;
        int n = Math.Min(points.Count, halfWidths.Count);
        if (n < 3) return;
        double speed = EndSpeed(stroke.Speeds);
        if (speed < 0.9) return;
        double strength = Math.Clamp((speed - 0.9) / 2.5, 0.0, 1.0);
        double taperLength = 10 + 14 * strength;
        double baseHalf = stroke.BaseThickness / 2;
        double floor = baseHalf * 0.06;

        double accumulated = 0;
        for (int i = n - 1; i >= 1; i--)
        {
            accumulated += Distance(points[i], points[i - 1]);
            double factor = Math.Clamp(accumulated / taperLength, 0.0, 1.0);
            double scaled = halfWidths[i] * factor * factor;
            halfWidths[i] = Math.Max(floor, Math.Min(halfWidths[i], scaled));
            if (accumulated > taperLength) break;
        }

        var last = points[^1];
        var prev = points[^2];
        double dx = last.X - prev.X, dy = last.Y - prev.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 0.0001) return;
        double extension = 1.5 + 4 * strength;
        points.Add(new Point(last.X + dx / length * extension, last.Y + dy / length * extension));
        halfWidths.Add(floor);
    }

    private static double EndSpeed(List<double> speeds)
    {
        if (speeds.Count == 0) return 0;
        int take = Math.Min(3, speeds.Count);
        double sum = 0;
        for (int i = speeds.Count - take; i < speeds.Count; i++) sum += speeds[i];
        return sum / take;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(InkLayer);
        var p = point.Position;
        _overUiPanel = IsOverUiPanel(e.OriginalSource);
        if (!_sessions.TryGetValue(e.Pointer.PointerId, out var session))
        {
            UpdateEraserVisual(p, e.OriginalSource);
            return;
        }

        if (session.ArcSweeping)
        {
            UpdatePendingArc(p);
            return;
        }

        if (session.Selecting)
        {
            UpdateSelectGesture(p);
            return;
        }

        if (session.SnapActive)
        {
            UpdateBoardSnap(session, p);
            return;
        }

        if (session.HeightSizing)
        {
            UpdatePendingSolid(p);
            return;
        }

        if (session.ShapeDraft is not null)
        {
            UpdateShapeDraft(session, p);
            return;
        }

        if (session.Erasing)
        {
            if (!point.Properties.IsLeftButtonPressed) return;
            if (AppSettings.SpeedEraser)
            {
                long now = Stopwatch.GetTimestamp();
                double dtMs = (now - session.EraseLastTimestamp) * 1000.0 / Stopwatch.Frequency;
                double segment = Distance(p, session.EraseLastPoint);
                session.EraseLastPoint = p;
                session.EraseLastTimestamp = now;
                if (dtMs > 0.5)
                {
                    double speed = segment / dtMs;
                    double boost = Math.Clamp(speed / 6.0, 0, 1);
                    double max = Math.Max(MaxEraserRadius, _eraserRadius);
                    double target = _eraserRadius * 0.65
                        + (max - _eraserRadius * 0.65) * Math.Pow(boost, 2);
                    session.EraseRadiusEffective += (target - session.EraseRadiusEffective) * 0.35;
                }
            }
            else session.EraseRadiusEffective = _eraserRadius;
            UpdateEraserVisual(p, e.OriginalSource, session);
            EraseAt(session, p);
            return;
        }

        if (session.Laser is not null)
        {
            var lastLaser = session.Laser.Points[^1];
            if (Math.Abs(p.X - lastLaser.X) < MinSampleDistance
                && Math.Abs(p.Y - lastLaser.Y) < MinSampleDistance) return;
            AppendLaserPoint(session.Laser, p);
            return;
        }

        if (session.Current is null) return;
        var last = session.Current.Points[^1];
        if (Math.Abs(p.X - last.X) < MinSampleDistance && Math.Abs(p.Y - last.Y) < MinSampleDistance) return;
        AppendStrokePoint(session.Current, p);
    }

    private static double MinSampleDistance => AppSettings.SampleRate switch
    {
        AnnotationSampleRate.High => 0.6,
        AnnotationSampleRate.Low => 2.4,
        _ => 1.2
    };

    private void OnPointerExited(object sender, PointerRoutedEventArgs e) => HideEraserVisual();

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        InkLayer.ReleasePointerCapture(e.Pointer);
        if (!_sessions.Remove(e.Pointer.PointerId, out var session)) return;
        FinishSession(session);
        e.Handled = true;
    }

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_sessions.Remove(e.Pointer.PointerId, out var session)) return;
        FinishSession(session);
    }

    private void FinishSession(PointerSession session)
    {
        if (session.ArcSweeping)
        {
            session.ArcSweeping = false;
            EnterShapeConfirmPhase();
            return;
        }

        if (session.Selecting)
        {
            session.Selecting = false;
            FinishSelectGesture();
            return;
        }

        if (session.SnapActive)
        {
            FinishBoardSnap(session);
            return;
        }

        if (session.HeightSizing)
        {
            session.HeightSizing = false;
            // 立体：第二步松手即成形，不再弹确认条
            CommitPendingShape();
            return;
        }

        FinishShapeDraft(session);
        if (session.Current is not null) FinishPenStroke(session.Current);
        session.Current = null;
        if (session.Laser is not null) FinishLaserStroke(session.Laser);
        session.Laser = null;
        CommitErase(session);
        bool wasErasing = session.Erasing;
        session.Erasing = false;
        HideEraserVisual(session);
        if (wasErasing) EraserVisual.Visibility = Visibility.Collapsed;
    }

    private void FinishAllSessions()
    {
        foreach (var session in _sessions.Values) FinishSession(session);
        _sessions.Clear();
        HideEraserVisual();
    }

    private void FinishPenStroke(BoardStroke stroke)
    {
        if (stroke.Points.Count == 1)
        {
            var p = stroke.Points[0];
            var p2 = new Point(p.X + 0.5, p.Y);
            stroke.Points.Add(p2);
            stroke.HalfWidths.Add(stroke.HalfWidths.Count > 0 ? stroke.HalfWidths[^1] : 1);
            if (stroke.Visual is Polyline line) line.Points.Add(p2);
        }
        if (stroke.Kind == PenKind.Soft)
        {
            if (AppSettings.PenTaperCorrection)
            {
                SmoothHalfWidths(stroke);
                TaperSoftInkEnd(stroke);
            }
            _softDirty.Remove(stroke);
            RebuildSoftInk(stroke);
        }
        RefreshBounds(stroke);
    }

    private void EraseAt(PointerSession session, Point position)
    {
        for (int i = _strokes.Count - 1; i >= 0; i--)
        {
            var stroke = _strokes[i];
            if (_sessions.Values.Any(s => ReferenceEquals(s.Current, stroke))) continue;
            var fragments = FragmentStroke(session, stroke, position);
            if (fragments is null) continue;
            int visualIndex = InkLayer.Children.IndexOf(stroke.Visual);
            _strokes.RemoveAt(i);
            InkLayer.Children.Remove(stroke.Visual);
            if (stroke.HiddenVisual is { } hiddenVisual) InkLayer.Children.Remove(hiddenVisual);

            if (!session.EraseFragments.Remove(stroke))
            {
                session.EraseRemoved.Add(stroke);
                session.EraseRemovedIndex[stroke] = i;
            }
            session.EraseFragmentIndex.Remove(stroke);
            for (int f = 0; f < fragments.Count; f++)
            {
                _strokes.Insert(i + f, fragments[f]);
                // 笔迹可能还有立体图形的隐藏棱，视觉索引与笔迹索引不再一一对应，插入位置必须夹紧
                int insertAt = visualIndex >= 0
                    ? Math.Min(visualIndex + f, InkLayer.Children.Count)
                    : InkLayer.Children.Count;
                InkLayer.Children.Insert(insertAt, fragments[f].Visual);
                session.EraseFragments.Add(fragments[f]);
                session.EraseFragmentIndex[fragments[f]] = i + f;
            }
            _redo.Clear();
            UpdateHistoryButtons();
        }
    }

    private static List<BoardStroke>? FragmentStroke(PointerSession session, BoardStroke stroke, Point eraser)
    {
        var points = stroke.Points;
        int count = points.Count;
        double margin = session.EraseRadiusEffective + stroke.BaseThickness;
        if (eraser.X < stroke.MinX - margin || eraser.X > stroke.MaxX + margin
            || eraser.Y < stroke.MinY - margin || eraser.Y > stroke.MaxY + margin) return null;

        // 几何图形是一整个对象：碰到任意一段（含隐藏棱）就整块擦掉，不做断笔
        if (stroke.Shape != ShapeKind.None)
        {
            double reach = session.EraseRadiusEffective + stroke.BaseThickness;
            bool touched = IsTouched(points, eraser, reach) || IsTouched(stroke.HiddenPoints, eraser, reach);
            return touched ? [] : null;
        }

        var erased = new bool[count];
        bool hit = false;
        for (int i = 0; i < count; i++)
        {
            double reach = session.EraseRadiusEffective + HalfWidthAt(stroke, i);
            double dx = eraser.X - points[i].X, dy = eraser.Y - points[i].Y;
            if (dx * dx + dy * dy <= reach * reach)
            {
                erased[i] = true;
                hit = true;
            }
        }
        if (!hit) return null;

        var fragments = new List<BoardStroke>();
        int start = -1;
        for (int i = 0; i <= count; i++)
        {
            bool keep = i < count && !erased[i];
            if (keep)
            {
                if (start < 0) start = i;
            }
            else if (start >= 0)
            {
                fragments.Add(CreateFragment(stroke, start, i - 1));
                start = -1;
            }
        }
        return fragments;
    }

    private static double HalfWidthAt(BoardStroke stroke, int index)
        => stroke.Kind == PenKind.Soft && index < stroke.HalfWidths.Count
            ? stroke.HalfWidths[index] : stroke.BaseThickness / 2;

    private static bool IsTouched(IReadOnlyList<Point> points, Point eraser, double reach)
    {
        double reachSquared = reach * reach;
        foreach (var point in points)
        {
            double dx = eraser.X - point.X, dy = eraser.Y - point.Y;
            if (dx * dx + dy * dy <= reachSquared) return true;
        }
        return false;
    }

    private static BoardStroke CreateFragment(BoardStroke source, int from, int to)
    {
        var points = new List<Point>();
        var halfWidths = new List<double>();
        for (int i = from; i <= to; i++)
        {
            points.Add(source.Points[i]);
            halfWidths.Add(HalfWidthAt(source, i));
        }
        if (points.Count == 1)
        {
            points.Add(new Point(points[0].X + 0.5, points[0].Y));
            halfWidths.Add(halfWidths[0]);
        }

        var brush = new SolidColorBrush(source.Color);
        Shape visual = source.Kind == PenKind.Soft
            ? new Path { Fill = brush, IsHitTestVisible = false }
            : new Polyline
            {
                Stroke = brush,
                StrokeThickness = source.BaseThickness,
                Opacity = source.Kind == PenKind.Highlighter ? 0.35 : 1,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = source.Kind == PenKind.Highlighter ? PenLineCap.Flat : PenLineCap.Round,
                StrokeEndLineCap = source.Kind == PenKind.Highlighter ? PenLineCap.Flat : PenLineCap.Round,
                IsHitTestVisible = false
            };
        var fragment = new BoardStroke
        {
            Visual = visual,
            BaseThickness = source.BaseThickness,
            Kind = source.Kind,
            Color = source.Color,
            Shape = source.Shape,
            LineStyle = source.LineStyle
        };
        fragment.Points.AddRange(points);
        fragment.HalfWidths.AddRange(halfWidths);
        RefreshBounds(fragment);
        if (visual is Polyline line)
        {
            var dash = GeometryShapeStyle.DashArray(source.Shape, source.LineStyle);
            if (dash is not null) line.StrokeDashArray = dash;
            foreach (var p in points) line.Points.Add(p);
        }
        else RebuildSoftInk(fragment);
        return fragment;
    }

    private void CommitErase(PointerSession session)
    {
        if (session.EraseRemoved.Count == 0) return;
        var removed = session.EraseRemoved
            .OrderBy(s => session.EraseRemovedIndex.TryGetValue(s, out var idx) ? idx : int.MaxValue)
            .Select(s => (stroke: s, index: session.EraseRemovedIndex.TryGetValue(s, out var idx) ? idx : int.MaxValue))
            .ToList();
        var fragments = session.EraseFragments
            .OrderBy(s => session.EraseFragmentIndex.TryGetValue(s, out var idx) ? idx : int.MaxValue)
            .Select(s => (stroke: s, index: session.EraseFragmentIndex.TryGetValue(s, out var idx) ? idx : int.MaxValue))
            .ToList();
        session.EraseRemoved.Clear();
        session.EraseFragments.Clear();
        session.EraseRemovedIndex.Clear();
        session.EraseFragmentIndex.Clear();
        _undo.Push(new EditAction(
            () =>
            {
                foreach (var f in fragments) DetachStroke(f.stroke);
                foreach (var s in removed) AttachStrokeAt(s.stroke, s.index);
            },
            () =>
            {
                foreach (var s in removed) DetachStroke(s.stroke);
                foreach (var f in fragments) AttachStrokeAt(f.stroke, f.index);
            }));
        UpdateHistoryButtons();
    }

    private void AttachStroke(BoardStroke stroke)
    {
        _strokes.Add(stroke);
        InkLayer.Children.Add(stroke.Visual);
        if (stroke.HiddenVisual is { } hidden) InkLayer.Children.Add(hidden);
    }

    private void AttachStrokeAt(BoardStroke stroke, int index)
    {
        int at = Math.Min(index, _strokes.Count);
        _strokes.Insert(at, stroke);
        int visualIndex = Math.Min(at, InkLayer.Children.Count);
        InkLayer.Children.Insert(visualIndex, stroke.Visual);
        if (stroke.HiddenVisual is { } hidden)
            InkLayer.Children.Insert(Math.Min(visualIndex + 1, InkLayer.Children.Count), hidden);
    }

    private void DetachStroke(BoardStroke stroke)
    {
        _strokes.Remove(stroke);
        InkLayer.Children.Remove(stroke.Visual);
        if (stroke.HiddenVisual is { } hidden) InkLayer.Children.Remove(hidden);
    }

    private static void RefreshBounds(BoardStroke stroke)
    {
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var p in stroke.Points)
        {
            if (p.X < minX) minX = p.X;
            if (p.X > maxX) maxX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Y > maxY) maxY = p.Y;
        }
        if (minX > maxX) { minX = maxX = 0; minY = maxY = 0; }
        stroke.MinX = minX;
        stroke.MinY = minY;
        stroke.MaxX = maxX;
        stroke.MaxY = maxY;
    }

    private static double Distance(Point a, Point b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private void OnUndoClick(object sender, RoutedEventArgs e) => Undo();

    private void OnRedoClick(object sender, RoutedEventArgs e) => Redo();

    /// <summary>白板撤销/重做常驻显示，按当前页历史栈启用。</summary>
    private void UpdateHistoryButtons()
    {
        if (UndoButton is null || RedoButton is null || _pages.Count == 0) return;
        UndoButton.IsEnabled = _undo.Count > 0;
        RedoButton.IsEnabled = _redo.Count > 0;
    }

    private void Undo()
    {
        FinishAllSessions();
        if (_undo.Count == 0) return;
        var action = _undo.Pop();
        action.Undo();
        _redo.Push(action);
        UpdateHistoryButtons();
        RefreshPageOverviewIfVisible();
    }

    private void Redo()
    {
        FinishAllSessions();
        if (_redo.Count == 0) return;
        var action = _redo.Pop();
        action.Redo();
        _undo.Push(action);
        UpdateHistoryButtons();
        RefreshPageOverviewIfVisible();
    }

    private void ClearAll()
    {
        CancelPendingShape();
        FinishAllSessions();
        ClearSelection();
        _strokes.Clear();
        _laserStrokes.Clear();
        _undo.Clear();
        _redo.Clear();
        InkLayer.Children.Clear();
        foreach (var image in CurrentPage.Images) InkLayer.Children.Add(image.Visual);
        LaserLayer.Children.Clear();
        UpdateHistoryButtons();
        RefreshPageOverviewIfVisible();
    }

    private void ShowActionMenu(Point position)
    {
        var menu = new MenuFlyout();
        var undo = new MenuFlyoutItem { Text = "撤销", IsEnabled = _undo.Count > 0 };
        undo.Click += (_, _) => Undo();
        menu.Items.Add(undo);
        var redo = new MenuFlyoutItem { Text = "重做", IsEnabled = _redo.Count > 0 };
        redo.Click += (_, _) => Redo();
        menu.Items.Add(redo);
        menu.Items.Add(new MenuFlyoutSeparator());
        var clear = new MenuFlyoutItem { Text = "清空当前页", IsEnabled = _strokes.Count > 0 };
        clear.Click += (_, _) => ClearAll();
        menu.Items.Add(clear);
        menu.ShowAt(InkLayer, new FlyoutShowOptions { Position = position });
    }
}
