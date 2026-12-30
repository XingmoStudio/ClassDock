using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace ClassDock;

/// <summary>白板「工具」面板：尺规、图片，以及白板背景设置。</summary>
public sealed partial class LightBoardWindow
{
    private enum BoardBackgroundStyle
    {
        Blank,
        Dot,
        Grid
    }

    private const int MeasureToolMaxPerKind = 3;
    private readonly List<MeasureTool> _measureTools = [];
    private BoardBackgroundStyle _backgroundStyle = BoardBackgroundStyle.Grid;
    private Color _boardBackground = Color.FromArgb(0xFF, 0x10, 0x3F, 0x36);

    // ── 工具面板 ──

    private void ToggleToolsPanel()
    {
        HidePenPanel();
        HideEraserPanel();
        HideShapesPanel();
        if (ToolsPanel.Visibility == Visibility.Visible && !_closingPanels.Contains(ToolsPanel)) HideToolsPanel();
        else ShowSlidePanel(ToolsPanel);
    }

    private void HideToolsPanel() => HideSlidePanel(ToolsPanel);

    /// <summary>尺规层事件转发：量具自身接管拖动/旋转/伸缩，这里只做分发。</summary>
    private void HookRulerLayer()
    {
        RulerLayer.PointerMoved += OnRulerPointerMoved;
        RulerLayer.PointerReleased += OnRulerPointerReleased;
        RulerLayer.PointerCaptureLost += OnRulerPointerCaptureLost;
        RulerLayer.PointerWheelChanged += OnRulerPointerWheelChanged;
        // 量具没接住的按下（贴边画线）继续冒泡到这里，转成贴边的直线笔迹
        RulerLayer.AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler(OnRulerLayerPressed), handledEventsToo: true);
    }

    // ── 贴边画线（与屏幕批注一致） ──

    private TextBlock? _snapLabel;

    private MeasureSnap? TrySnapToAnyEdge(Point position)
    {
        MeasureSnap? best = null;
        double bestDistance = double.MaxValue;
        foreach (var tool in _measureTools)
        {
            if (tool.TrySnap(position, RulerLayer) is not { } snap) continue;
            double dx = snap.Projected.X - position.X, dy = snap.Projected.Y - position.Y;
            double distance = dx * dx + dy * dy;
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = snap;
        }
        return best;
    }

    /// <summary>按在尺边附近但量具自己没接住时：贴着尺边起一条直线笔迹。</summary>
    private void OnRulerLayerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Handled || _tool != BoardTool.Pen) return;
        var point = e.GetCurrentPoint(InkLayer);
        if (!point.Properties.IsLeftButtonPressed) return;
        if (!CanStartSession(e)) return;
        if (TrySnapToAnyEdge(point.Position) is not { } snap) return;

        InkLayer.CapturePointer(e.Pointer);
        var session = new PointerSession
        {
            PointerId = e.Pointer.PointerId,
            Tool = BoardTool.Pen,
            SnapActive = true,
            SnapStart = snap.Projected,
            SnapEdgeStart = snap.Start,
            SnapEdgeDir = snap.Dir,
            SnapEdgeLen = snap.Length,
            SnapOutward = snap.Outward,
            SnapDraft = BeginSnapDraft(snap.Projected)
        };
        _sessions[session.PointerId] = session;
        UpdateBoardSnap(session, snap.Projected);
        e.Handled = true;
    }

    private BoardStroke BeginSnapDraft(Point start)
    {
        var line = new Polyline
        {
            Stroke = new SolidColorBrush(_penColor),
            StrokeThickness = _penThickness,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false
        };
        line.Points.Add(start);
        var draft = new BoardStroke
        {
            Visual = line,
            BaseThickness = _penThickness,
            Kind = PenKind.Hard,
            Color = _penColor
        };
        draft.Points.Add(start);
        draft.MinX = draft.MaxX = start.X;
        draft.MinY = draft.MaxY = start.Y;
        InkLayer.Children.Add(line);
        return draft;
    }

    /// <summary>指针投影到尺边上作为终点，实时刷新直线与长度读数。</summary>
    private void UpdateBoardSnap(PointerSession session, Point position)
    {
        if (session.SnapDraft is not { } draft) return;
        double projected = (position.X - session.SnapEdgeStart.X) * session.SnapEdgeDir.X
                         + (position.Y - session.SnapEdgeStart.Y) * session.SnapEdgeDir.Y;
        projected = Math.Clamp(projected, 0, session.SnapEdgeLen);
        var end = new Point(
            session.SnapEdgeStart.X + session.SnapEdgeDir.X * projected,
            session.SnapEdgeStart.Y + session.SnapEdgeDir.Y * projected);

        var points = DensifySegment(session.SnapStart, end);
        draft.Points.Clear();
        draft.Points.AddRange(points);
        RefreshBounds(draft);
        var line = (Polyline)draft.Visual;
        line.Points.Clear();
        foreach (var point in points) line.Points.Add(point);
        UpdateSnapLabel(end, projected, session.SnapOutward);
    }

    private void FinishBoardSnap(PointerSession session)
    {
        session.SnapActive = false;
        HideSnapLabel();
        if (session.SnapDraft is not { } draft) return;
        session.SnapDraft = null;
        if (draft.Points.Count < 2)
        {
            InkLayer.Children.Remove(draft.Visual);
            return;
        }
        RefreshBounds(draft);
        _strokes.Add(draft);
        _redo.Clear();
        _undo.Push(new EditAction(() => DetachStroke(draft), () => AttachStroke(draft)));
        UpdateHistoryButtons();
        RefreshPageOverviewIfVisible();
    }

    /// <summary>长度读数：和批注一样按厘米显示在落点外侧。</summary>
    private void UpdateSnapLabel(Point end, double lengthPx, Point outward)
    {
        if (_snapLabel is null)
        {
            _snapLabel = new TextBlock
            {
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(_penColor),
                IsHitTestVisible = false
            };
            RulerLayer.Children.Add(_snapLabel);
        }
        _snapLabel.Text = $"{lengthPx / (MeasureScale.Mm * 10):0.00}";
        Canvas.SetLeft(_snapLabel, end.X + outward.X * 30 - 14);
        Canvas.SetTop(_snapLabel, end.Y + outward.Y * 30 - 9);
    }

    private void HideSnapLabel()
    {
        if (_snapLabel is null) return;
        RulerLayer.Children.Remove(_snapLabel);
        _snapLabel = null;
    }

    private static List<Point> DensifySegment(Point a, Point b)
    {
        double length = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
        int steps = Math.Max(1, (int)Math.Ceiling(length / 6));
        var points = new List<Point>(steps + 1);
        for (int i = 0; i <= steps; i++)
            points.Add(new Point(a.X + (b.X - a.X) * i / steps, a.Y + (b.Y - a.Y) * i / steps));
        return points;
    }

    private void OnRulerToolClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }) return;
        HideToolsPanel();
        MeasureTool tool = tag switch
        {
            "Triangle45" => new TriangleTool(RulerLayer, TriangleKind.FortyFive),
            "Triangle3060" => new TriangleTool(RulerLayer, TriangleKind.ThirtySixty),
            "Protractor" => new ProtractorTool(RulerLayer),
            "Compass" => new BoardCompassTool(RulerLayer),
            _ => new BoardRulerTool(RulerLayer)
        };
        AddMeasureTool(tool);
    }

    /// <summary>新增一只量具：同类最多三只，落点按同类数量错开。</summary>
    private void AddMeasureTool(MeasureTool tool)
    {
        int sameKind = _measureTools.Count(t => t.Kind == tool.Kind);
        if (sameKind >= MeasureToolMaxPerKind)
        {
            RemoveMeasureTool(_measureTools.First(t => t.Kind == tool.Kind));
            sameKind = MeasureToolMaxPerKind - 1;
        }

        tool.CloseRequested += RemoveMeasureTool;
        // 画笔模式下按在尺边附近时，量具把这次按下让出去，改成贴边画线
        tool.SnapPassThrough = position => _tool == BoardTool.Pen && TrySnapToAnyEdge(position) is not null;
        _measureTools.Add(tool);
        RulerLayer.Children.Add(tool.Root);
        if (tool is BoardCompassTool compass)
        {
            compass.DrawStarted += OnCompassDrawStarted;
            compass.PencilMoved += OnCompassPencilMoved;
        }
        double width = Root.ActualWidth > 0 ? Root.ActualWidth : 1280;
        double height = Root.ActualHeight > 0 ? Root.ActualHeight : 800;
        tool.PlaceAt(new Point(width / 2 - 140 + sameKind * 32, height / 2 + sameKind * 32));
        tool.BringToFront();
    }

    private void RemoveMeasureTool(MeasureTool tool)
    {
        tool.EndGesture();
        if (tool is BoardCompassTool compass)
        {
            compass.DrawStarted -= OnCompassDrawStarted;
            compass.PencilMoved -= OnCompassPencilMoved;
            if (compass.Drawing)
            {
                compass.EndDraw();
                FinishCompassArc();
            }
        }
        RulerLayer.Children.Remove(tool.Root);
        _measureTools.Remove(tool);
    }

    // ── 圆规画出的弧落成白板笔迹 ──

    private BoardStroke? _compassArcStroke;

    private void OnCompassDrawStarted(Point center, double radius, double startAngle)
    {
        FinishCompassArc();
        double rad = startAngle * Math.PI / 180;
        var start = new Point(center.X + radius * Math.Cos(rad), center.Y + radius * Math.Sin(rad));
        var line = new Polyline
        {
            Stroke = new SolidColorBrush(_penColor),
            StrokeThickness = _penThickness,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false
        };
        line.Points.Add(start);
        var stroke = new BoardStroke
        {
            Visual = line,
            BaseThickness = _penThickness,
            Kind = PenKind.Hard,
            Color = _penColor
        };
        stroke.Points.Add(start);
        stroke.MinX = stroke.MaxX = start.X;
        stroke.MinY = stroke.MaxY = start.Y;
        _compassArcStroke = stroke;
        InkLayer.Children.Add(line);
    }

    private void OnCompassPencilMoved(Point position)
    {
        if (_compassArcStroke is not { } stroke) return;
        var last = stroke.Points[^1];
        if (Math.Abs(position.X - last.X) < 1.2 && Math.Abs(position.Y - last.Y) < 1.2) return;
        stroke.Points.Add(position);
        ((Polyline)stroke.Visual).Points.Add(position);
    }

    private void FinishCompassArc()
    {
        if (_compassArcStroke is not { } stroke) return;
        _compassArcStroke = null;
        if (stroke.Points.Count < 3)
        {
            InkLayer.Children.Remove(stroke.Visual);
            return;
        }
        RefreshBounds(stroke);
        _strokes.Add(stroke);
        _redo.Clear();
        _undo.Push(new EditAction(() => DetachStroke(stroke), () => AttachStroke(stroke)));
        UpdateHistoryButtons();
        RefreshPageOverviewIfVisible();
    }

    private void OnRulerPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_measureTools.Count == 0) return;
        var point = e.GetCurrentPoint(RulerLayer).Position;
        if (_measureTools.FirstOrDefault(t => t.RayDragging && t.GesturePointerId == e.Pointer.PointerId) is { } ray)
        {
            ray.DragRay(point);
            return;
        }
        if (_measureTools.FirstOrDefault(t => t.Gesture != MeasureGesture.None && t.GesturePointerId == e.Pointer.PointerId) is { } tool)
            tool.PointerMoved(point, e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift));
    }

    private void OnRulerPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        RulerLayer.ReleasePointerCapture(e.Pointer);
        foreach (var tool in _measureTools)
            if (tool.GesturePointerId == e.Pointer.PointerId) tool.EndGesture();
        foreach (var compass in _measureTools.OfType<BoardCompassTool>())
            if (compass.Drawing) compass.EndDraw();
        FinishCompassArc();
    }

    private void OnRulerPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        foreach (var tool in _measureTools)
            if (tool.GesturePointerId == e.Pointer.PointerId) tool.EndGesture();
        foreach (var compass in _measureTools.OfType<BoardCompassTool>())
            if (compass.Drawing) compass.EndDraw();
        FinishCompassArc();
    }

    /// <summary>滚轮旋转落在指针所在的那只量具上。</summary>
    private void OnRulerPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (ToolFromSource(e.OriginalSource) is not { } tool) return;
        int delta = e.GetCurrentPoint(RulerLayer).Properties.MouseWheelDelta;
        if (delta == 0) return;
        tool.RotateByWheel(delta > 0 ? 2 : -2);
        e.Handled = true;
    }

    private MeasureTool? ToolFromSource(object? source)
    {
        var element = source as DependencyObject;
        while (element is not null)
        {
            if (element is FrameworkElement { Tag: MeasureTool tool }) return tool;
            if (ReferenceEquals(element, RulerLayer)) return null;
            element = VisualTreeHelper.GetParent(element);
        }
        return null;
    }

    // ── 白板背景 ──

    private void OnBackgroundSettingsClick(object sender, RoutedEventArgs e)
    {
        if (!Root.Resources.TryGetValue("BackgroundFlyout", out object? resource) || resource is not Flyout flyout) return;
        UpdateBackgroundSelection();
        // 等“更多”菜单收起后再弹，避免两个浮层同时打开
        DispatcherQueue.TryEnqueue(() => flyout.ShowAt(MoreButton));
    }

    private void OnBoardBackgroundColorClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string hex }) return;
        _boardBackground = ParseHex(hex);
        _customBackgroundSelected = false;
        ApplyBoardBackground();
        UpdateBackgroundSelection();
    }

    private bool _customBackgroundSelected;

    /// <summary>自定义颜色：点开取色浮层，选到的颜色立刻作为背景。</summary>
    private void OnBoardCustomColorClick(object sender, RoutedEventArgs e)
    {
        if (!Root.Resources.TryGetValue("CustomBackgroundFlyout", out object? resource) || resource is not Flyout flyout) return;
        if (Root.Resources.TryGetValue("BackgroundFlyout", out object? background) && background is Flyout opened) opened.Hide();
        DispatcherQueue.TryEnqueue(() => flyout.ShowAt(MoreButton));
    }

    private void OnBoardCustomColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        _boardBackground = args.NewColor;
        _customBackgroundSelected = true;
        ApplyBoardBackground();
        UpdateBackgroundSelection();
    }

    private void OnBoardBackgroundStyleClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }) return;
        _backgroundStyle = tag switch
        {
            "Blank" => BoardBackgroundStyle.Blank,
            "Dot" => BoardBackgroundStyle.Dot,
            _ => BoardBackgroundStyle.Grid
        };
        ApplyBoardBackground();
        UpdateBackgroundSelection();
    }

    private void ApplyBoardBackground()
    {
        Root.Background = new SolidColorBrush(_boardBackground);
        bool light = RelativeLuminance(_boardBackground) > 0.45;
        Color tint = light ? Colors.Black : Colors.White;
        MinorGridBrush.Color = Color.FromArgb(light ? (byte)0x12 : (byte)0x10, tint.R, tint.G, tint.B);
        MajorGridBrush.Color = Color.FromArgb(light ? (byte)0x22 : (byte)0x1A, tint.R, tint.G, tint.B);
        DrawGrid();
    }

    /// <summary>背景浮层里的选中态：颜色块/样式卡都打上绿色对勾（与批注设置一致）。</summary>
    private void UpdateBackgroundSelection()
    {
        if (!Root.Resources.TryGetValue("BackgroundFlyout", out object? resource) || resource is not Flyout flyout) return;
        if (flyout.Content is not DependencyObject content) return;

        foreach (var button in EnumerateButtons(content))
        {
            if (button.Tag is not string tag) continue;
            bool selected;
            if (tag.StartsWith('#'))
            {
                selected = ParseHex(tag).Equals(_boardBackground);
                button.BorderThickness = new Thickness(selected ? 2.5 : 1);
                button.BorderBrush = selected ? AccentBrush : SwatchBorderBrush;
                button.Content = selected ? CreateCheckBadge() : null;
            }
            else if (tag == "Custom")
            {
                button.BorderThickness = new Thickness(_customBackgroundSelected ? 2 : 1);
                button.BorderBrush = _customBackgroundSelected ? AccentBrush : SwatchBorderBrush;
                ApplyStyleBadge(button, _customBackgroundSelected);
            }
            else
            {
                selected = tag switch
                {
                    "Blank" => _backgroundStyle == BoardBackgroundStyle.Blank,
                    "Dot" => _backgroundStyle == BoardBackgroundStyle.Dot,
                    _ => _backgroundStyle == BoardBackgroundStyle.Grid
                };
                button.BorderThickness = new Thickness(selected ? 2 : 1);
                button.BorderBrush = selected ? AccentBrush : SwatchBorderBrush;
                ApplyStyleBadge(button, selected);
            }
        }
    }

    private readonly Dictionary<Button, Border> _styleBadges = [];

    /// <summary>样式卡片右上角的对勾浮层（只在第一次时包一层 Grid）。</summary>
    private void ApplyStyleBadge(Button button, bool selected)
    {
        if (!_styleBadges.TryGetValue(button, out var badge))
        {
            var original = button.Content as UIElement;
            var overlay = new Grid();
            if (original is not null) overlay.Children.Add(original);
            badge = CreateCheckBadge();
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            badge.VerticalAlignment = VerticalAlignment.Top;
            overlay.Children.Add(badge);
            button.Content = overlay;
            _styleBadges[button] = badge;
        }
        badge.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Border CreateCheckBadge() => new()
    {
        Width = 24,
        Height = 24,
        CornerRadius = new CornerRadius(12),
        Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x12, 0xB7, 0x6A)),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new FontIcon
        {
            Glyph = "\uE73E",
            FontSize = 13,
            Foreground = new SolidColorBrush(Colors.White)
        }
    };

    /// <summary>按逻辑树遍历按钮：浮层内容在弹出前还没进可视树，只能走 Panel.Children。</summary>
    private static IEnumerable<Button> EnumerateButtons(DependencyObject root)
    {
        if (root is Button button) yield return button;
        switch (root)
        {
            case Panel panel:
                foreach (var child in panel.Children)
                    foreach (var found in EnumerateButtons(child)) yield return found;
                break;
            case Border { Child: { } borderChild }:
                foreach (var found in EnumerateButtons(borderChild)) yield return found;
                break;
            case ContentControl { Content: DependencyObject content }:
                foreach (var found in EnumerateButtons(content)) yield return found;
                break;
        }
    }
}
