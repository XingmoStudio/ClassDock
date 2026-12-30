using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace ClassDock;

public sealed partial class LightBoardWindow
{
    /// <summary>白板几何与批注共用同一轮廓生成函数，草稿在抬笔时才进入页面历史。</summary>
    private BoardStroke BeginShapeDraft(Point position)
    {
        var kind = GeometrySettings.SelectedShape;
        var style = GeometrySettings.LineStyle;
        var line = new Polyline
        {
            Stroke = new SolidColorBrush(_penColor),
            StrokeThickness = GeometrySettings.Thickness,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false
        };
        var dash = GeometryShapeStyle.DashArray(kind, style);
        if (dash is not null) line.StrokeDashArray = dash;
        if (kind is ShapeKind.Arc or ShapeKind.Sector) line.StrokeDashArray = [3, 2];
        line.Points.Add(position);

        var draft = new BoardStroke
        {
            Visual = line,
            BaseThickness = GeometrySettings.Thickness,
            Kind = PenKind.Hard,
            Color = _penColor,
            Shape = kind,
            LineStyle = style
        };
        // 立体图形的隐藏棱、双支曲线的第二段，都借用这条伴生折线
        if (IsSolidShape(kind) || ShapeBranches.HasSecondBranch(kind))
        {
            var secondLine = new Polyline
            {
                Stroke = new SolidColorBrush(_penColor),
                StrokeThickness = GeometrySettings.Thickness,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false
            };
            if (IsSolidShape(kind)) secondLine.StrokeDashArray = [4, 3];
            draft.HiddenVisual = secondLine;
            InkLayer.Children.Add(secondLine);
        }
        // 多步图形的过程提示：立体先拖底面，圆弧/扇形以按下点为圆心调范围
        if (IsSolidShape(kind))
            ShowShapeBar("第 1 步 · 拖出底面范围", ShapeTitle(kind));
        else if (kind is ShapeKind.Arc or ShapeKind.Sector)
            ShowShapeBar("第 1 步 · 拖出虚线圆确定半径", ShapeTitle(kind));
        draft.Points.Add(position);
        draft.MinX = draft.MaxX = position.X;
        draft.MinY = draft.MaxY = position.Y;
        InkLayer.Children.Add(line);
        return draft;
    }

    /// <summary>公式校验通过后的第二步：切换到几何工具，提示用户框选函数图像区域。</summary>
    private void BeginFunctionPlacement()
    {
        CancelPendingShape();
        // 进入放置前清掉上一次的选框/手柄，避免松手后还留着框
        ClearSelection();
        _functionPlacementPending = true;
        _tool = BoardTool.Geometry;
        foreach (var tool in _tools) tool.IsChecked = ReferenceEquals(tool, GeometryTool);
        HidePenPanel();
        HideEraserPanel();
        HideToolsPanel();
        ShowShapeBar("第 2 步 · 框选函数图像区域", "函数图像");
    }

    /// <summary>函数图像等待第二步框选；期间任何工具下拖动都按几何草稿处理。</summary>
    private bool _functionPlacementPending;

    private void UpdateShapeDraft(PointerSession session, Point end)
    {
        var draft = session.ShapeDraft!;
        var points = AnnotationCanvasWindow.BuildDraftPoints(
            draft.Shape, session.ShapeStart, end, GeometrySettings.PolygonSides);
        var branch = ShapeBranches.HasSecondBranch(draft.Shape)
            ? AnnotationCanvasWindow.BuildBranchPoints(draft.Shape, session.ShapeStart, end)
            : null;
        ApplyDraftPoints(draft, points, branch);
    }

    private void FinishShapeDraft(PointerSession session)
    {
        if (session.ShapeDraft is not { } draft) return;
        session.ShapeDraft = null;
        if (ShapeExtent(draft.Points) < 3)
        {
            InkLayer.Children.Remove(draft.Visual);
            if (draft.HiddenVisual is { } hidden) InkLayer.Children.Remove(hidden);
            return;
        }

        if (draft.Shape is ShapeKind.Arc or ShapeKind.Sector)
        {
            // 第一步只保留虚线圆，松手后停顿，等待第二次按下扫掠
            _shapePending = draft;
            _shapePhase = ShapePhase.ArcSweep;
            _pendingCenter = session.ShapeStart;
            _pendingRadius = Math.Max(2, (draft.MaxX - draft.MinX) / 2);
            ShowShapeBar("第 2 步 · 按下并旋转确定圆弧范围", ShapeTitle(draft.Shape));
            return;
        }

        if (IsSolidShape(draft.Shape))
        {
            // 立体：保留真实底面，第二次拖动整体拉伸高度
            _shapePending = draft;
            _shapePhase = ShapePhase.SolidHeight;
            _pendingBasePoints = draft.Points.ToArray();
            ShowShapeBar("第 2 步 · 按住并拖动确定高度", ShapeTitle(draft.Shape));
            return;
        }

        // 函数图像：框选区域本身就是第二次确认，松手即成形
        if (draft.Shape == ShapeKind.FunctionPlot)
        {
            // 必须先登记为待确认图形，CommitPendingShape 才会把它写进当前页
            _shapePending = draft;
            CommitPendingShape();
            return;
        }

        _shapePending = draft;
        EnterShapeConfirmPhase();
    }

    private static double ShapeExtent(IReadOnlyList<Point> points)
    {
        if (points.Count == 0) return 0;
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var point in points)
        {
            minX = Math.Min(minX, point.X);
            minY = Math.Min(minY, point.Y);
            maxX = Math.Max(maxX, point.X);
            maxY = Math.Max(maxY, point.Y);
        }
        return Math.Max(maxX - minX, maxY - minY);
    }

    // ── 几何绘制阶段：立体先底面再高度，其余图形画完先确认 ──

    private enum ShapePhase
    {
        None,
        SolidHeight,
        ArcSweep,
        Confirm
    }

    private ShapePhase _shapePhase;
    private BoardStroke? _shapePending;
    private Point[] _pendingBasePoints = [];
    private Point _pendingCenter;
    private double _pendingRadius;
    private double _pendingStartAngle, _pendingLastAngle, _pendingSweep;
    private Polyline? _angleMarker;

    private static bool IsSolidShape(ShapeKind kind)
        => kind is ShapeKind.Cube or ShapeKind.Cuboid or ShapeKind.Cylinder or ShapeKind.Cone
            or ShapeKind.Prism or ShapeKind.Pyramid;

    private static bool IsMultiStepShape(ShapeKind kind)
        => IsSolidShape(kind) || kind is ShapeKind.Arc or ShapeKind.Sector;

    private string ShapeTitle(ShapeKind kind)
    {
        foreach (var option in GeometrySettings.CommonShapes)
            if (option.Kind == kind) return option.Name;
        foreach (var option in GeometrySettings.SolidShapes)
            if (option.Kind == kind) return option.Name;
        foreach (var option in GeometrySettings.CoordinateShapes)
            if (option.Kind == kind) return option.Name;
        return "图形";
    }

    private void ShowShapeBar(string step, string title)
    {
        ShapeConfirmStep.Text = step;
        ShapeConfirmStep.Visibility = string.IsNullOrEmpty(step) ? Visibility.Collapsed : Visibility.Visible;
        ShapeConfirmTitle.Text = title;
        ShapeConfirmBar.Visibility = Visibility.Visible;
    }

    private void HideShapeBar()
    {
        if (ShapeConfirmBar is not null) ShapeConfirmBar.Visibility = Visibility.Collapsed;
    }

    private void EnterShapeConfirmPhase()
    {
        if (_shapePending is null)
        {
            _shapePhase = ShapePhase.None;
            HideShapeBar();
            return;
        }

        _shapePhase = ShapePhase.Confirm;
        string style = _shapePending.LineStyle switch
        {
            ShapeLineStyle.Dash => "虚线",
            ShapeLineStyle.Dot => "点划线",
            _ => "实线"
        };
        ShowShapeBar($"粗细 {_shapePending.BaseThickness:0.#} · {style}", $"确认绘制 {ShapeTitle(_shapePending.Shape)}");
    }

    /// <summary>立体第二步：带符号高度（向上为负=正立，向下为正=倒立）；正方体锁定为底面边长。</summary>
    private void UpdatePendingSolid(Point pointer)
    {
        if (_shapePending is not { } draft || _pendingBasePoints.Length < 2) return;
        double baseY = (_pendingBasePoints.Min(p => p.Y) + _pendingBasePoints.Max(p => p.Y)) / 2;
        double delta = pointer.Y - baseY;
        if (Math.Abs(delta) < GeometrySolidParts.MinHeight) delta = delta > 0 ? GeometrySolidParts.MinHeight : -GeometrySolidParts.MinHeight;
        // 正方体：高度等于底面边长，拖动只切换正立/倒立，不会再被拉成长方体
        if (draft.Shape == ShapeKind.Cube) delta = Math.Sign(delta) * GeometrySolidParts.CubeEdgeLength(_pendingBasePoints);

        var (visible, hidden) = GeometrySolidParts.Build(
            draft.Shape, _pendingBasePoints, delta, GeometrySettings.PolygonSides);
        ApplyDraftPoints(draft, visible, hidden);
    }


    private void BeginArcSweep(Point pointer)
    {
        if (_shapePending is not { } draft) return;
        ClearAngleOverlay();
        _pendingStartAngle = AnnotationCanvasWindow.AngleDegrees(_pendingCenter, pointer);
        _pendingLastAngle = _pendingStartAngle;
        _pendingSweep = 0;

        var line = (Polyline)draft.Visual;
        var dash = GeometryShapeStyle.DashArray(draft.Shape, draft.LineStyle);
        if (dash is null) line.StrokeDashArray?.Clear();
        else line.StrokeDashArray = dash;

        if (draft.Shape == ShapeKind.Sector)
        {
            _angleMarker = new Polyline
            {
                Stroke = new SolidColorBrush(draft.Color),
                StrokeThickness = 1.4,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false
            };
            InkLayer.Children.Add(_angleMarker);
        }
        UpdatePendingArc(pointer);
    }

    private void UpdatePendingArc(Point pointer)
    {
        if (_shapePending is not { } draft) return;
        double angle = AnnotationCanvasWindow.AngleDegrees(_pendingCenter, pointer);
        double delta = (angle - _pendingLastAngle + 540) % 360 - 180;
        _pendingSweep = Math.Clamp(_pendingSweep + delta, -360, 360);
        _pendingLastAngle = angle;
        ApplyDraftPoints(draft, AnnotationCanvasWindow.BuildArcSweepPoints(
            _pendingCenter, _pendingRadius, _pendingStartAngle, _pendingSweep, draft.Shape == ShapeKind.Sector));

        if (draft.Shape != ShapeKind.Sector || _angleMarker is null) return;
        double markerRadius = Math.Clamp(_pendingRadius * 0.24, 16, 36);
        var markerPoints = AnnotationCanvasWindow.BuildAngleMarkerPoints(
            _pendingCenter, markerRadius, _pendingStartAngle, _pendingSweep);
        _angleMarker.Points.Clear();
        foreach (var point in markerPoints) _angleMarker.Points.Add(point);

        double middle = (_pendingStartAngle + _pendingSweep / 2) * Math.PI / 180;
        double labelRadius = markerRadius + 26;
        double x = _pendingCenter.X + Math.Cos(middle) * labelRadius;
        double y = _pendingCenter.Y + Math.Sin(middle) * labelRadius;
        ShapeAngleLabel.Text = AnnotationCanvasWindow.FormatAngle(_pendingSweep);
        ShapeAngleLabel.Margin = new Thickness(
            Math.Clamp(x - 34, 8, Math.Max(8, Root.ActualWidth - 120)),
            Math.Clamp(y - 12, 8, Math.Max(8, Root.ActualHeight - 36)), 0, 0);
        ShapeAngleLabel.Visibility = Visibility.Visible;
    }

    private void ClearAngleOverlay()
    {
        if (_angleMarker is not null)
        {
            InkLayer.Children.Remove(_angleMarker);
            _angleMarker = null;
        }
        if (ShapeAngleLabel is not null) ShapeAngleLabel.Visibility = Visibility.Collapsed;
    }

    private static void ApplyDraftPoints(BoardStroke draft, List<Point> points, List<Point>? hiddenPoints = null)
    {
        draft.Points.Clear();
        draft.Points.AddRange(points);
        RefreshBounds(draft);
        var line = (Polyline)draft.Visual;
        line.Points.Clear();
        foreach (var point in points) line.Points.Add(point);

        draft.HiddenPoints.Clear();
        if (draft.HiddenVisual is Polyline hiddenLine)
        {
            hiddenLine.Points.Clear();
            if (hiddenPoints is not null)
            {
                draft.HiddenPoints.AddRange(hiddenPoints);
                foreach (var point in hiddenPoints) hiddenLine.Points.Add(point);
            }
        }
    }


    private void CommitPendingShape()
    {
        if (_shapePending is not { } draft) return;
        _shapePending = null;
        _shapePhase = ShapePhase.None;
        _pendingBasePoints = [];
        _functionPlacementPending = false;
        // 落笔后收起选框与手柄，避免松手时框选残留在画布上
        ClearSelection();
        ClearAngleOverlay();
        HideShapeBar();
        RefreshBounds(draft);
        _strokes.Add(draft);
        _redo.Clear();
        _undo.Push(new EditAction(() => DetachStroke(draft), () => AttachStroke(draft)));
        UpdateHistoryButtons();
        RefreshPageOverviewIfVisible();
    }

    private void CancelPendingShape()
    {
        if (_shapePending is { } draft)
        {
            InkLayer.Children.Remove(draft.Visual);
            if (draft.HiddenVisual is { } hidden) InkLayer.Children.Remove(hidden);
        }
        _shapePending = null;
        _shapePhase = ShapePhase.None;
        _pendingBasePoints = [];
        _functionPlacementPending = false;
        ClearAngleOverlay();
        HideShapeBar();
    }

    private void OnShapeConfirmOk(object sender, RoutedEventArgs e) => CommitPendingShape();

    private void OnShapeConfirmCancel(object sender, RoutedEventArgs e) => CancelPendingShape();
}
