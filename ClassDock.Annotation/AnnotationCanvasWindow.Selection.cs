using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;

namespace ClassDock;

/// <summary>批注画布的选择：框选、整体移动/缩放/旋转与克隆、删除。
/// 与轻白板的同名功能保持一致，只是没有图片对象与分页保存。</summary>
public sealed partial class AnnotationCanvasWindow
{
    /// <summary>变换撤销用的笔迹快照。</summary>
    private sealed class SelectSnapshot
    {
        public required InkStroke Stroke { get; init; }
        public required Point[] Points { get; init; }
        public required Point[] Hidden { get; init; }
        public required double[] HalfWidths { get; init; }
        public required double VisibleThickness { get; init; }
        public required double HiddenThickness { get; init; }
    }

    private enum SelectGesture
    {
        None,
        Band,
        Move,
        Scale,
        Rotate
    }

    private readonly List<InkStroke> _selection = [];
    private Canvas? _adornerHost;
    private Rectangle? _bandVisual;
    private FrameworkElement? _actionBar;
    private SelectGesture _selectGesture;
    private string _activeHandle = "";
    private Point _selStart;
    private Point _selStartLocal;
    private Point _bandEnd;
    private Point _lastPointer;
    private Rect _gestureBounds;
    private List<SelectSnapshot> _gestureSnapshots = [];
    private double _pendingRotation;

    private const double HandleSize = 11;
    private const double RotateHandleOffset = 30;
    private const double RotateHandleSize = 22;
    private const double CloneOffset = 24;

    // ── 选择状态 ──

    private void ClearSelection()
    {
        _selection.Clear();
        SelectionLayer.Children.Clear();
        _adornerHost = null;
        _bandVisual = null;
        _actionBar = null;
    }

    private Rect SelectionBounds()
    {
        if (_selection.Count == 0) return Rect.Empty;
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var stroke in _selection)
        {
            minX = Math.Min(minX, stroke.MinX);
            minY = Math.Min(minY, stroke.MinY);
            maxX = Math.Max(maxX, stroke.MaxX);
            maxY = Math.Max(maxY, stroke.MaxY);
        }
        return new Rect(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY));
    }

    // ── 选择框与手柄 ──

    private void RefreshSelectionAdorner()
    {
        EnsureAdornerHost();
        ClearActionBar();
        var rect = SelectionBounds();
        if (_selection.Count == 0 || rect.IsEmpty || rect.Width <= 0)
        {
            SelectionLayer.Children.Clear();
            _adornerHost = null;
            return;
        }

        var frame = new Rectangle
        {
            Width = rect.Width,
            Height = rect.Height,
            Stroke = AccentBrush,
            StrokeThickness = 1.4,
            StrokeDashArray = [4, 3],
            Fill = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
            IsHitTestVisible = false
        };
        Canvas.SetLeft(frame, rect.X);
        Canvas.SetTop(frame, rect.Y);
        _adornerHost!.Children.Add(frame);

        AddHandle("nw", new Point(rect.Left, rect.Top));
        AddHandle("n", new Point(rect.X + rect.Width / 2, rect.Top));
        AddHandle("ne", new Point(rect.Right, rect.Top));
        AddHandle("e", new Point(rect.Right, rect.Y + rect.Height / 2));
        AddHandle("se", new Point(rect.Right, rect.Bottom));
        AddHandle("s", new Point(rect.X + rect.Width / 2, rect.Bottom));
        AddHandle("sw", new Point(rect.Left, rect.Bottom));
        AddHandle("w", new Point(rect.Left, rect.Y + rect.Height / 2));

        double topX = rect.X + rect.Width / 2, topY = rect.Top;
        var stem = new Line
        {
            X1 = topX, Y1 = topY, X2 = topX, Y2 = topY - RotateHandleOffset,
            Stroke = AccentBrush,
            StrokeThickness = 1.2,
            StrokeDashArray = [2, 2],
            IsHitTestVisible = false
        };
        _adornerHost!.Children.Add(stem);

        // 旋转手柄：圆形按钮加旋转图标，与八个方块缩放手柄区分开
        var rotateHandle = new Border
        {
            Width = RotateHandleSize,
            Height = RotateHandleSize,
            CornerRadius = new CornerRadius(RotateHandleSize / 2),
            Background = new SolidColorBrush(Colors.White),
            BorderBrush = AccentBrush,
            BorderThickness = new Thickness(1.8),
            Tag = "rotate",
            Child = new FontIcon { Glyph = "\uE7AD", FontSize = 11, Foreground = AccentBrush }
        };
        ToolTipService.SetToolTip(rotateHandle, "按住拖动旋转所选内容");
        rotateHandle.PointerPressed += OnSelectionHandlePressed;
        Canvas.SetLeft(rotateHandle, topX - RotateHandleSize / 2);
        Canvas.SetTop(rotateHandle, topY - RotateHandleOffset - RotateHandleSize / 2);
        _adornerHost!.Children.Add(rotateHandle);

        if (_selectGesture == SelectGesture.Rotate)
        {
            var badge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x1B, 0x1B, 0x1B)),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(7, 1, 7, 2),
                Child = new TextBlock
                {
                    Text = $"{_pendingRotation:0}°",
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Colors.White)
                }
            };
            Canvas.SetLeft(badge, topX + RotateHandleSize / 2 + 4);
            Canvas.SetTop(badge, topY - RotateHandleOffset - 9);
            _adornerHost!.Children.Add(badge);
        }

        if (_selectGesture == SelectGesture.None) AddSelectionActions(rect);
    }

    private void EnsureAdornerHost()
    {
        if (_adornerHost is not null)
        {
            _adornerHost.Children.Clear();
            return;
        }
        _adornerHost = new Canvas();
        SelectionLayer.Children.Add(_adornerHost);
    }

    private void AddHandle(string tag, Point position)
    {
        var handle = new Border
        {
            Width = HandleSize,
            Height = HandleSize,
            CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(Colors.White),
            BorderBrush = AccentBrush,
            BorderThickness = new Thickness(1.4),
            Tag = tag
        };
        ToolTipService.SetToolTip(handle, "拖动调整大小");
        handle.PointerPressed += OnSelectionHandlePressed;
        Canvas.SetLeft(handle, position.X - HandleSize / 2);
        Canvas.SetTop(handle, position.Y - HandleSize / 2);
        _adornerHost!.Children.Add(handle);
    }

    private void OnSelectionHandlePressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }) return;
        e.Handled = true;
        var position = e.GetCurrentPoint(Root).Position;
        StartSelectGesture(tag == "rotate" ? SelectGesture.Rotate : SelectGesture.Scale, position, e, tag);
    }

    // ── 操作条：克隆 / 删除 ──

    private void ClearActionBar()
    {
        if (_actionBar is null) return;
        SelectionLayer.Children.Remove(_actionBar);
        _actionBar = null;
    }

    private void AddSelectionActions(Rect rect)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        row.Children.Add(BuildSelectionAction("\uE8C8", "克隆", CloneSelection));
        row.Children.Add(BuildSelectionAction("\uE74D", "删除", DeleteSelection));

        var bar = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x1F, 0x00, 0x00, 0x00)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            Child = row
        };
        SelectionLayer.Children.Add(bar);
        _actionBar = bar;

        bar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = bar.DesiredSize;
        double viewWidth = Root.ActualWidth > 0 ? Root.ActualWidth : rect.Right + size.Width;
        double viewHeight = Root.ActualHeight > 0 ? Root.ActualHeight : rect.Bottom + size.Height;
        double x = rect.X + rect.Width / 2 - size.Width / 2;
        double y = rect.Bottom + 14;
        if (y + size.Height > viewHeight - 8) y = rect.Top - size.Height - 14;
        Canvas.SetLeft(bar, Math.Clamp(x, 8, Math.Max(8, viewWidth - size.Width - 8)));
        Canvas.SetTop(bar, Math.Max(8, y));
    }

    private static Button BuildSelectionAction(string glyph, string text, Action action)
    {
        var content = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(new FontIcon
        {
            Glyph = glyph,
            FontSize = 15,
            Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x2B, 0x2B, 0x2B))
        });
        content.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x2B, 0x2B, 0x2B))
        });
        var button = new Button
        {
            Content = content,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(14, 6, 14, 6),
            CornerRadius = new CornerRadius(6)
        };
        button.Click += (_, _) => action();
        return button;
    }

    // ── 手势 ──

    private void BeginSelectInteraction(Point position, PointerRoutedEventArgs e)
    {
        if (_selectGesture != SelectGesture.None) return;
        if (_selection.Count > 0 && SelectionBounds().Contains(position))
        {
            StartSelectGesture(SelectGesture.Move, position, e);
            return;
        }
        ClearSelection();
        StartSelectGesture(SelectGesture.Band, position, e);
    }

    private void StartSelectGesture(SelectGesture gesture, Point start, PointerRoutedEventArgs e, string handle = "")
    {
        _selectGesture = gesture;
        _activeHandle = handle;
        _selStart = start;
        _lastPointer = start;
        _bandEnd = start;
        _gestureBounds = SelectionBounds();
        _gestureSnapshots = CaptureSnapshots();
        _selStartLocal = start;
        _pendingRotation = 0;

        Root.CapturePointer(e.Pointer);
        var session = new PointerSession
        {
            PointerId = e.Pointer.PointerId,
            Tool = AnnotationTool.Select,
            Selecting = true
        };
        _sessions[session.PointerId] = session;
        HideEraserVisual();
    }

    private void UpdateSelectGesture(Point position)
    {
        _lastPointer = position;
        switch (_selectGesture)
        {
            case SelectGesture.Band:
                _bandEnd = position;
                UpdateBandVisual();
                break;

            case SelectGesture.Move:
            {
                double dx = position.X - _selStart.X, dy = position.Y - _selStart.Y;
                ApplyLiveMatrix(new Matrix { M11 = 1, M22 = 1, OffsetX = dx, OffsetY = dy });
                RefreshSelectionAdorner();
                break;
            }

            case SelectGesture.Scale:
            {
                var (scaleX, scaleY, anchor) = ScaleFactors(position);
                ApplyLiveMatrix(new Matrix
                {
                    M11 = scaleX,
                    M22 = scaleY,
                    OffsetX = anchor.X * (1 - scaleX),
                    OffsetY = anchor.Y * (1 - scaleY)
                });
                RefreshSelectionAdorner();
                break;
            }

            case SelectGesture.Rotate:
            {
                var center = Center(_gestureBounds);
                double delta = AngleOf(center, position) - AngleOf(center, _selStartLocal);
                ApplyLiveMatrix(RotateMatrix(center, delta));
                _pendingRotation = delta;
                RefreshSelectionAdorner();
                break;
            }
        }
    }

    /// <summary>缩放系数：角手柄双向、边手柄单向，最小保留 6% 避免翻面。</summary>
    private (double ScaleX, double ScaleY, Point Anchor) ScaleFactors(Point position)
    {
        var rect = _gestureBounds;
        Point anchor = _activeHandle switch
        {
            "nw" => new Point(rect.Right, rect.Bottom),
            "ne" => new Point(rect.Left, rect.Bottom),
            "se" => new Point(rect.Left, rect.Top),
            "sw" => new Point(rect.Right, rect.Top),
            "n" => new Point(rect.X, rect.Bottom),
            "s" => new Point(rect.X, rect.Top),
            "e" => new Point(rect.Left, rect.Y),
            _ => new Point(rect.Right, rect.Y)
        };
        bool horizontal = _activeHandle is not ("n" or "s");
        bool vertical = _activeHandle is not ("e" or "w");
        double startX = _selStartLocal.X - anchor.X, startY = _selStartLocal.Y - anchor.Y;
        double scaleX = horizontal && Math.Abs(startX) > 2 ? (position.X - anchor.X) / startX : 1;
        double scaleY = vertical && Math.Abs(startY) > 2 ? (position.Y - anchor.Y) / startY : 1;
        return (Math.Clamp(scaleX, 0.06, 12), Math.Clamp(scaleY, 0.06, 12), anchor);
    }

    private static double AngleOf(Point center, Point p)
        => Math.Atan2(p.Y - center.Y, p.X - center.X) * 180 / Math.PI;

    private static Point Center(Rect rect) => new(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);

    private void UpdateBandVisual()
    {
        if (_bandVisual is null)
        {
            _bandVisual = new Rectangle
            {
                Stroke = AccentBrush,
                StrokeThickness = 1.2,
                StrokeDashArray = [3, 2],
                Fill = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)),
                IsHitTestVisible = false
            };
            SelectionLayer.Children.Add(_bandVisual);
        }
        var rect = RectFrom(_selStart, _bandEnd);
        _bandVisual.Width = rect.Width;
        _bandVisual.Height = rect.Height;
        Canvas.SetLeft(_bandVisual, rect.X);
        Canvas.SetTop(_bandVisual, rect.Y);
    }

    private static Rect RectFrom(Point a, Point b) => new(
        Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    private static bool Intersects(Rect a, Rect b)
        => a.Left <= b.Right && b.Left <= a.Right && a.Top <= b.Bottom && b.Top <= a.Bottom;

    private void ApplyLiveMatrix(Matrix matrix)
    {
        foreach (var stroke in _selection)
        {
            stroke.Visual.RenderTransform = new MatrixTransform { Matrix = matrix };
            if (stroke.HiddenVisual is { } hidden) hidden.RenderTransform = new MatrixTransform { Matrix = matrix };
        }
    }

    private void FinishSelectGesture()
    {
        var gesture = _selectGesture;
        _selectGesture = SelectGesture.None;
        _activeHandle = "";
        if (gesture == SelectGesture.Band)
        {
            if (_bandVisual is not null)
            {
                SelectionLayer.Children.Remove(_bandVisual);
                _bandVisual = null;
            }
            SelectInBand(RectFrom(_selStart, _bandEnd));
            return;
        }

        if (_selection.Count > 0 && gesture is SelectGesture.Move or SelectGesture.Scale or SelectGesture.Rotate)
        {
            if (gesture == SelectGesture.Move)
            {
                double dx = _lastPointer.X - _selStart.X, dy = _lastPointer.Y - _selStart.Y;
                BakeStrokes(new Matrix { M11 = 1, M22 = 1, OffsetX = dx, OffsetY = dy });
            }
            else if (gesture == SelectGesture.Scale)
            {
                var (scaleX, scaleY, anchor) = ScaleFactors(_lastPointer);
                BakeStrokes(new Matrix
                {
                    M11 = scaleX,
                    M22 = scaleY,
                    OffsetX = anchor.X * (1 - scaleX),
                    OffsetY = anchor.Y * (1 - scaleY)
                });
            }
            else
            {
                var center = Center(_gestureBounds);
                double delta = AngleOf(center, _lastPointer) - AngleOf(center, _selStartLocal);
                BakeStrokes(RotateMatrix(center, delta));
            }
            foreach (var stroke in _selection)
            {
                stroke.Visual.RenderTransform = null;
                if (stroke.HiddenVisual is { } hidden) hidden.RenderTransform = null;
            }
        }

        PushTransformUndo(gesture);
        _pendingRotation = 0;
        RefreshSelectionAdorner();
    }

    private void SelectInBand(Rect band)
    {
        ClearSelection();
        if (band.Width < 2 && band.Height < 2) band = new Rect(band.X - 3, band.Y - 3, 6, 6);

        foreach (var stroke in _strokes)
        {
            var bounds = new Rect(stroke.MinX, stroke.MinY,
                Math.Max(1, stroke.MaxX - stroke.MinX), Math.Max(1, stroke.MaxY - stroke.MinY));
            bool inBand = band.Contains(new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2))
                || Intersects(band, bounds);
            if (inBand) _selection.Add(stroke);
        }
        RefreshSelectionAdorner();
    }

    // ── 变换烘焙 / 快照 / 撤销 ──

    private List<SelectSnapshot> CaptureSnapshots()
        => _selection.Select(stroke => new SelectSnapshot
        {
            Stroke = stroke,
            Points = stroke.Points.ToArray(),
            Hidden = stroke.HiddenPoints.ToArray(),
            HalfWidths = stroke.HalfWidths.ToArray(),
            VisibleThickness = stroke.Visual is Polyline visible ? visible.StrokeThickness : 0,
            HiddenThickness = stroke.HiddenVisual is Polyline hidden ? hidden.StrokeThickness : 0
        }).ToList();

    private void PushTransformUndo(SelectGesture gesture)
    {
        if (gesture is not (SelectGesture.Move or SelectGesture.Scale or SelectGesture.Rotate)) return;
        if (_gestureSnapshots.Count == 0) return;

        var before = _gestureSnapshots;
        var after = CaptureSnapshots();
        _gestureSnapshots = [];
        // 只是点选没有实际变换：不写进历史
        if (SameSnapshots(before, after)) return;

        _redo.Clear();
        _undo.Push(new EditAction(
            () =>
            {
                foreach (var snapshot in before) RestoreSnapshot(snapshot);
                RefreshSelectionAdorner();
            },
            () =>
            {
                foreach (var snapshot in after) RestoreSnapshot(snapshot);
                RefreshSelectionAdorner();
            }));
        UpdateHistoryButtons();
    }

    private static bool SameSnapshots(List<SelectSnapshot> before, List<SelectSnapshot> after)
    {
        if (before.Count != after.Count) return false;
        for (int i = 0; i < before.Count; i++)
        {
            if (!before[i].Points.SequenceEqual(after[i].Points)) return false;
            if (!before[i].HalfWidths.SequenceEqual(after[i].HalfWidths)) return false;
        }
        return true;
    }

    private static void RestoreSnapshot(SelectSnapshot snapshot)
    {
        var stroke = snapshot.Stroke;
        stroke.Points.Clear();
        stroke.Points.AddRange(snapshot.Points);
        stroke.HiddenPoints.Clear();
        stroke.HiddenPoints.AddRange(snapshot.Hidden);
        stroke.HalfWidths.Clear();
        stroke.HalfWidths.AddRange(snapshot.HalfWidths);
        if (stroke.Visual is Polyline visible && snapshot.VisibleThickness > 0)
            visible.StrokeThickness = snapshot.VisibleThickness;
        if (stroke.HiddenVisual is Polyline hidden && snapshot.HiddenThickness > 0)
            hidden.StrokeThickness = snapshot.HiddenThickness;
        RebuildInkGeometry(stroke, 1);
    }

    /// <summary>把矩阵烘焙进点坐标；软笔的半宽按缩放比例一起放大。</summary>
    private void BakeStrokes(Matrix matrix)
    {
        double scale = Math.Sqrt(Math.Abs(matrix.M11 * matrix.M22 - matrix.M12 * matrix.M21));
        if (scale <= 0 || double.IsNaN(scale)) scale = 1;
        foreach (var stroke in _selection)
        {
            for (int i = 0; i < stroke.Points.Count; i++) stroke.Points[i] = ApplyMatrix(matrix, stroke.Points[i]);
            for (int i = 0; i < stroke.HiddenPoints.Count; i++)
                stroke.HiddenPoints[i] = ApplyMatrix(matrix, stroke.HiddenPoints[i]);
            RebuildInkGeometry(stroke, scale);
        }
    }

    /// <summary>按当前点集合重建视觉；scale 为变换倍率，1 表示原样恢复。</summary>
    private static void RebuildInkGeometry(InkStroke stroke, double scale)
    {
        if (Math.Abs(scale - 1) > 0.001)
        {
            for (int i = 0; i < stroke.HalfWidths.Count; i++) stroke.HalfWidths[i] *= scale;
            if (stroke.Visual is Polyline visible)
                visible.StrokeThickness = Math.Max(0.6, visible.StrokeThickness * scale);
            if (stroke.HiddenVisual is Polyline hidden)
                hidden.StrokeThickness = Math.Max(0.6, hidden.StrokeThickness * scale);
        }

        if (stroke.Visual is Polyline line)
        {
            line.Points.Clear();
            foreach (var point in stroke.Points) line.Points.Add(point);
            if (line.StrokeThickness <= 0) line.StrokeThickness = stroke.BaseThickness;
        }
        else RebuildSoftInk(stroke);

        if (stroke.HiddenVisual is Polyline hiddenLine)
        {
            hiddenLine.Points.Clear();
            foreach (var point in stroke.HiddenPoints) hiddenLine.Points.Add(point);
        }
        RefreshBounds(stroke);
    }

    private static Point ApplyMatrix(Matrix matrix, Point p)
        => new(p.X * matrix.M11 + p.Y * matrix.M21 + matrix.OffsetX,
            p.X * matrix.M12 + p.Y * matrix.M22 + matrix.OffsetY);

    private static Matrix RotateMatrix(Point center, double degrees)
    {
        double rad = degrees * Math.PI / 180;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        return new Matrix
        {
            M11 = cos,
            M12 = sin,
            M21 = -sin,
            M22 = cos,
            OffsetX = center.X - center.X * cos + center.Y * sin,
            OffsetY = center.Y - center.X * sin - center.Y * cos
        };
    }

    // ── 克隆 / 删除 ──

    /// <summary>克隆当前选择：复制一份并偏移若干像素，克隆体保持选中可直接拖走。</summary>
    private void CloneSelection()
    {
        if (_selection.Count == 0) return;
        FinishAllSessions();
        var added = new List<InkStroke>();
        foreach (var source in _selection)
        {
            var clone = CloneInkStroke(source);
            for (int i = 0; i < clone.Points.Count; i++)
                clone.Points[i] = new Point(clone.Points[i].X + CloneOffset, clone.Points[i].Y + CloneOffset);
            for (int i = 0; i < clone.HiddenPoints.Count; i++)
                clone.HiddenPoints[i] = new Point(clone.HiddenPoints[i].X + CloneOffset, clone.HiddenPoints[i].Y + CloneOffset);
            RebuildInkGeometry(clone, 1);
            InkLayer.Children.Add(clone.Visual);
            if (clone.HiddenVisual is { } hidden) InkLayer.Children.Add(hidden);
            _strokes.Add(clone);
            added.Add(clone);
        }
        _redo.Clear();
        _undo.Push(new EditAction(
            () =>
            {
                foreach (var stroke in added) DetachStroke(stroke);
                ClearSelection();
            },
            () =>
            {
                foreach (var stroke in added) AttachStroke(stroke);
                ClearSelection();
                _selection.AddRange(added);
                RefreshSelectionAdorner();
            }));
        UpdateHistoryButtons();
        ClearSelection();
        _selection.AddRange(added);
        RefreshSelectionAdorner();
    }

    private static InkStroke CloneInkStroke(InkStroke source)
    {
        var brush = new SolidColorBrush(source.Color);
        Polyline? sourceLine = source.Visual as Polyline;
        Shape visual = sourceLine is not null
            ? new Polyline
            {
                Stroke = sourceLine.Stroke,
                StrokeThickness = sourceLine.StrokeThickness,
                StrokeLineJoin = sourceLine.StrokeLineJoin,
                StrokeStartLineCap = sourceLine.StrokeStartLineCap,
                StrokeEndLineCap = sourceLine.StrokeEndLineCap,
                Opacity = sourceLine.Opacity,
                IsHitTestVisible = false
            }
            : new Path { Fill = brush, IsHitTestVisible = false };
        // 虚线样式不能整份复用同一个 DoubleCollection（XAML 集合只能属于一个元素），逐项复制
        if (visual is Polyline lineVisual) CopyDashArray(sourceLine, lineVisual);

        var clone = new InkStroke
        {
            Visual = visual,
            BaseThickness = source.BaseThickness,
            Kind = source.Kind,
            Color = source.Color,
            Shape = source.Shape,
            LineStyle = source.LineStyle
        };
        clone.Points.AddRange(source.Points);
        clone.HalfWidths.AddRange(source.HalfWidths);
        clone.HiddenPoints.AddRange(source.HiddenPoints);
        RefreshBounds(clone);

        if (source.HiddenVisual is Polyline sourceHidden)
        {
            var hidden = new Polyline
            {
                Stroke = sourceHidden.Stroke,
                StrokeThickness = sourceHidden.StrokeThickness,
                StrokeLineJoin = sourceHidden.StrokeLineJoin,
                IsHitTestVisible = false
            };
            CopyDashArray(sourceHidden, hidden);
            clone.HiddenVisual = hidden;
        }
        RebuildInkGeometry(clone, 1);
        return clone;
    }

    /// <summary>把虚线样式逐项复制到新折线上，避免共享集合引发参数异常。</summary>
    private static void CopyDashArray(Polyline? source, Polyline target)
    {
        if (source?.StrokeDashArray is not { Count: > 0 } dash) return;
        var copy = new DoubleCollection();
        foreach (double value in dash) copy.Add(value);
        target.StrokeDashArray = copy;
    }

    private void DeleteSelection()
    {
        if (_selection.Count == 0) return;
        var removed = _selection.ToList();
        var removedIndex = removed
            .Select(stroke => (stroke, index: _strokes.IndexOf(stroke)))
            .OrderBy(item => item.index)
            .ToList();
        foreach (var stroke in removed) DetachStroke(stroke);
        ClearSelection();
        _redo.Clear();
        _undo.Push(new EditAction(
            () =>
            {
                foreach (var (stroke, index) in removedIndex) AttachStrokeAt(stroke, index);
            },
            () =>
            {
                foreach (var stroke in removed) DetachStroke(stroke);
                ClearSelection();
            }));
        UpdateHistoryButtons();
    }
}
