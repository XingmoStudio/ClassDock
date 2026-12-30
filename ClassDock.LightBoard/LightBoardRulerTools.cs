using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace ClassDock;

/// <summary>
/// 白板直尺：直接复用屏幕批注里的「屏幕刻度尺」造型——半透明尺身、顶部刻度带、
/// 左下关闭、右下缩放/旋转/长度三枚圆钮。拖动、旋转、缩放、伸缩都走尺规基类。
/// </summary>
internal sealed class BoardRulerTool : MeasureTool
{
    private const double MmToLogicalPx = 96.0 / 25.4;
    private const double CmPx = 10 * MmToLogicalPx;
    private const double EndMargin = 10;
    private const double BaseHeight = 100;
    private const double TickBandHeight = 32;
    private const int MinCm = 15;
    private const int MaxCm = 100;

    private readonly List<(Point A, Point B)> _edges = [];
    private readonly Canvas _host = new();

    private int _cmCount = MinCm;

    public BoardRulerTool(Canvas layer) : base(layer)
    {
        Root.Children.Add(_host);
        Rebuild();
    }

    public override MeasureKind Kind => MeasureKind.Ruler;

    public override string DisplayName => "直尺";

    public override IReadOnlyList<(Point A, Point B)> SnapEdges => _edges;

    protected override Point LocalCentroid => new(Root.Width / 2, Root.Height / 2);

    protected override double ResizeSize => _cmCount;

    protected override bool SetResizeSize(double value)
    {
        int rounded = (int)Math.Round(Math.Clamp(value, MinCm, MaxCm));
        if (rounded == _cmCount) return false;
        _cmCount = rounded;
        Rebuild();
        return true;
    }

    /// <summary>与批注里完全一致的尺身：刻度自顶边向下悬挂，厘米刻度右侧标数字。</summary>
    private void Rebuild()
    {
        _host.Children.Clear();
        _edges.Clear();

        double rulerWidth = _cmCount * CmPx + EndMargin * 2;
        var tickBrush = MeasureToolVisuals.TickStroke;
        var numberBrush = MeasureToolVisuals.NumberForeground;

        var tickCanvas = new Canvas { Width = rulerWidth - 2, Height = TickBandHeight };
        for (int mm = 0; mm <= _cmCount * 10; mm++)
        {
            double x = EndMargin + mm * MmToLogicalPx;
            bool isCm = mm % 10 == 0;
            tickCanvas.Children.Add(new Line
            {
                X1 = x, Y1 = 0, X2 = x,
                Y2 = isCm ? 15 : mm % 5 == 0 ? 10 : 6.5,
                Stroke = tickBrush,
                StrokeThickness = isCm ? 1.1 : 0.7
            });
            if (!isCm) continue;
            var label = new TextBlock
            {
                Text = (mm / 10).ToString(),
                FontSize = 10,
                Foreground = numberBrush
            };
            Canvas.SetLeft(label, x + 2);
            Canvas.SetTop(label, 16);
            tickCanvas.Children.Add(label);
        }

        var tickBand = new Border
        {
            Height = TickBandHeight,
            Background = MeasureToolVisuals.TickBandFill,
            BorderBrush = MeasureToolVisuals.TickBandBorder,
            BorderThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(5, 5, 0, 0),
            Child = tickCanvas
        };

        var closeButton = MeasureToolVisuals.MakeButton(
            MeasureToolVisuals.BuildCloseIcon(), "收回直尺", OnClosePressed);
        closeButton.HorizontalAlignment = HorizontalAlignment.Left;
        closeButton.VerticalAlignment = VerticalAlignment.Bottom;
        closeButton.Margin = new Thickness(12, 0, 0, 11);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 12, 11)
        };
        actions.Children.Add(MeasureToolVisuals.MakeButton(
            MeasureToolVisuals.BuildGlyph("\uE8A3", 13), "缩放（100% / 125% / 150%）", OnZoomPressed));
        actions.Children.Add(MeasureToolVisuals.MakeButton(
            MeasureToolVisuals.BuildGlyph("\uE72C", 13), "按住拖动旋转，滚轮也可旋转", OnRotatePressed));
        actions.Children.Add(MeasureToolVisuals.MakeButton(
            MeasureToolVisuals.BuildExpandIcon(), "按住左右滑动调整长度", OnResizePressed));

        var body = new Grid();
        body.Children.Add(closeButton);
        body.Children.Add(actions);

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(tickBand);
        Grid.SetRow(body, 1);
        layout.Children.Add(body);

        var ruler = new Border
        {
            Width = rulerWidth,
            Height = BaseHeight,
            CornerRadius = new CornerRadius(6),
            Background = MeasureToolVisuals.BodyFill,
            BorderBrush = MeasureToolVisuals.BodyBorder,
            BorderThickness = new Thickness(1),
            Child = layout
        };
        ruler.PointerPressed += (_, e) => HandleBodyPressed(e);
        _host.Children.Add(ruler);

        Root.Width = rulerWidth;
        Root.Height = BaseHeight;
        Pivot = new Point(rulerWidth / 2, BaseHeight / 2);
        _edges.Add((new Point(0, 0), new Point(rulerWidth, 0)));
        ApplyTransform();
    }
}

/// <summary>
/// 白板圆规：直接复用屏幕批注里的圆规造型——深色铰链、白色捏柄、金属针尖与带黑色保护壳的铅笔笔尖，
/// 针尖与笔尖之间虚线相连并标注半径读数。按住笔尖旋转即可画弧。
/// </summary>
internal sealed class BoardCompassTool : MeasureTool
{
    private const double LegLength = 380;
    private const double PivotTop = 118;
    private const double MinHalfAngle = 6;
    private const double MaxHalfAngle = 30;
    private const double DefaultHalfAngle = 15;

    private readonly List<(Point A, Point B)> _edges = [];
    private readonly Canvas _host = new();

    private double _halfAngle = DefaultHalfAngle;
    private Polyline? _radiusLine;
    private TextBlock? _radiusLabel;

    /// <summary>正在按住笔尖画弧。</summary>
    public bool Drawing { get; private set; }

    /// <summary>画弧开始：圆心、半径、起始角。</summary>
    public event Action<Point, double, double>? DrawStarted;

    /// <summary>画弧过程中笔尖落点。</summary>
    public event Action<Point>? PencilMoved;

    public BoardCompassTool(Canvas layer) : base(layer)
    {
        Root.Children.Add(_host);
        Rebuild();
    }

    public override MeasureKind Kind => MeasureKind.Compass;

    public override string DisplayName => "圆规";

    public override IReadOnlyList<(Point A, Point B)> SnapEdges => _edges;

    protected override Point LocalCentroid => new(Root.Width / 2, PivotTop);

    protected override double ResizeSize => _halfAngle;

    protected override bool SetResizeSize(double value)
    {
        double target = Math.Clamp(value, MinHalfAngle, MaxHalfAngle);
        if (Math.Abs(target - _halfAngle) < 0.2) return false;
        _halfAngle = target;
        Rebuild();
        return true;
    }

    /// <summary>开口半径：针尖到笔尖的距离。</summary>
    private double RadiusPx => 2 * LegLength * Math.Sin(_halfAngle * Math.PI / 180);

    /// <summary>针尖在容器内的局部坐标。</summary>
    private Point NeedleLocal() => new(
        Root.Width / 2 - LegLength * Math.Sin(_halfAngle * Math.PI / 180),
        PivotTop + LegLength * Math.Cos(_halfAngle * Math.PI / 180));

    /// <summary>针尖在尺规图层上的位置（圆心）。</summary>
    public Point NeedleOnLayer()
    {
        var needle = NeedleLocal();
        return new Point(Anchor.X + (needle.X - Pivot.X) * Zoom, Anchor.Y + (needle.Y - Pivot.Y) * Zoom);
    }

    /// <summary>笔尖在尺规图层上的位置。</summary>
    public Point PencilOnLayer()
    {
        var needle = NeedleOnLayer();
        double radius = RadiusPx * Zoom;
        double rad = Angle * Math.PI / 180;
        return new Point(needle.X + radius * Math.Cos(rad), needle.Y + radius * Math.Sin(rad));
    }

    /// <summary>指针移动后补发笔尖位置，供白板把弧线落成笔迹。</summary>
    protected override void OnAfterPointerMoved()
    {
        if (Drawing) PencilMoved?.Invoke(PencilOnLayer());
    }

    private void Rebuild()
    {
        _host.Children.Clear();
        _edges.Clear();

        double theta = _halfAngle * Math.PI / 180;
        double sin = Math.Sin(theta), cos = Math.Cos(theta);
        double width = 2 * LegLength * sin + 170;
        double height = PivotTop + LegLength * cos + 46;
        double halfW = width / 2;
        double tipsY = PivotTop + LegLength * cos;
        double needleX = halfW - LegLength * sin;
        double pencilX = halfW + LegLength * sin;

        _radiusLine = new Polyline
        {
            Stroke = MeasureToolVisuals.RayStroke,
            StrokeThickness = 2.5,
            StrokeDashArray = [4, 3],
            IsHitTestVisible = false
        };
        _radiusLine.Points.Add(new Point(needleX, tipsY));
        _radiusLine.Points.Add(new Point(pencilX, tipsY));
        _host.Children.Add(_radiusLine);

        var needleLeg = BuildLeg(-_halfAngle, halfW, needle: true);
        var pencilLeg = BuildLeg(_halfAngle, halfW, needle: false);
        needleLeg.PointerPressed += (_, e) => HandleBodyPressed(e);
        pencilLeg.PointerPressed += (_, e) => HandleBodyPressed(e);
        _host.Children.Add(needleLeg);
        _host.Children.Add(pencilLeg);
        var hinge = new Border
        {
            Width = 76,
            Height = 88,
            CornerRadius = new CornerRadius(20),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x3C, 0x40, 0x48))
        };
        Canvas.SetLeft(hinge, halfW - 38);
        Canvas.SetTop(hinge, PivotTop - 44);
        hinge.PointerPressed += (_, e) => HandleBodyPressed(e);
        _host.Children.Add(hinge);

        // 把柄处的移动按钮（按住拖动整只圆规）
        var move = new Border
        {
            Width = 46,
            Height = 46,
            CornerRadius = new CornerRadius(23),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x56, 0x5C, 0x66)),
            Child = BuildMoveIcon()
        };
        ToolTipService.SetToolTip(move, "按住拖动圆规");
        Canvas.SetLeft(move, halfW - 23);
        Canvas.SetTop(move, PivotTop - 23);
        move.PointerPressed += (_, e) => HandleBodyPressed(e);
        _host.Children.Add(move);

        var knob = new Border
        {
            Width = 18,
            Height = 26,
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xF2, 0xF3, 0xF5)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xD7, 0xDA, 0xDE)),
            BorderThickness = new Thickness(1)
        };
        Canvas.SetLeft(knob, halfW - 9);
        Canvas.SetTop(knob, PivotTop - 76);
        knob.PointerPressed += (_, e) => HandleBodyPressed(e);
        _host.Children.Add(knob);

        var close = MeasureToolVisuals.MakeButton(MeasureToolVisuals.BuildCloseIcon(), "收回圆规", OnClosePressed);
        Canvas.SetLeft(close, halfW - 13);
        Canvas.SetTop(close, 8);
        _host.Children.Add(close);

        var resize = MeasureToolVisuals.MakeButton(
            MeasureToolVisuals.BuildExpandIcon(), "按住左右滑动调整开口", OnResizePressed);
        Canvas.SetLeft(resize, halfW + 0.58 * LegLength * sin + 34);
        Canvas.SetTop(resize, PivotTop + 0.58 * LegLength * cos - 13);
        _host.Children.Add(resize);

        var rotate = MeasureToolVisuals.MakeButton(
            MeasureToolVisuals.BuildGlyph("\uE72C", 13), "按住拖动旋转，Shift 以 1° 吸附", OnRotatePressed);
        Canvas.SetLeft(rotate, halfW - 13);
        Canvas.SetTop(rotate, 42);
        _host.Children.Add(rotate);

        _radiusLabel = new TextBlock
        {
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Text = $"r={RadiusPx / (10 * 96.0 / 25.4):0.0}",
            Foreground = MeasureToolVisuals.RayStroke,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(_radiusLabel, halfW - 20);
        Canvas.SetTop(_radiusLabel, tipsY + 10);
        _host.Children.Add(_radiusLabel);

        // 笔尖命中区（含黑色保护壳）：按住旋转画弧
        var drawZone = new Border
        {
            Width = 46,
            Height = 46,
            CornerRadius = new CornerRadius(23),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
        };
        ToolTipService.SetToolTip(drawZone, "按住旋转画圆");
        Canvas.SetLeft(drawZone, pencilX - 23);
        Canvas.SetTop(drawZone, tipsY - 49);
        drawZone.PointerPressed += OnPencilPressed;
        _host.Children.Add(drawZone);

        Root.Width = width;
        Root.Height = height;
        Pivot = new Point(needleX, tipsY);
        _edges.Add((new Point(needleX, tipsY), new Point(pencilX, tipsY)));
        ApplyTransform();
    }

    /// <summary>按住笔尖：以针尖为圆心开始旋转画弧。</summary>
    private void OnPencilPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        if (IsBusy) return;
        BringToFront();
        GesturePointerId = e.Pointer.PointerId;
        BeginRotate(e.GetCurrentPoint(Layer).Position);
        Drawing = true;
        DrawStarted?.Invoke(NeedleOnLayer(), RadiusPx * Zoom, Angle);
        Layer.CapturePointer(e.Pointer);
    }

    /// <summary>结束画弧（由白板在指针抬起/捕获丢失时调用）。</summary>
    public void EndDraw()
    {
        Drawing = false;
        EndGesture();
    }

    private static Canvas BuildLeg(double angle, double pivotX, bool needle)
    {
        var leg = new Canvas { Width = 30, Height = 24 + LegLength };

        var bar = new Border
        {
            Width = 24,
            Height = LegLength - 6,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xF2, 0xF3, 0xF5)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xD7, 0xDA, 0xDE)),
            BorderThickness = new Thickness(1)
        };
        Canvas.SetLeft(bar, 3);
        Canvas.SetTop(bar, 24);
        leg.Children.Add(bar);

        if (needle)
        {
            var collar = new Border
            {
                Width = 18,
                Height = 12,
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xC9, 0xCC, 0xD2))
            };
            Canvas.SetLeft(collar, 6);
            Canvas.SetTop(collar, 24 + LegLength - 40);
            leg.Children.Add(collar);

            leg.Children.Add(new Polygon
            {
                Points = new PointCollection
                {
                    new Point(15, 24 + LegLength),
                    new Point(11, 24 + LegLength - 30),
                    new Point(19, 24 + LegLength - 30)
                },
                Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x87, 0x8C, 0x95))
            });
        }
        else
        {
            var pencil = new Border
            {
                Width = 30,
                Height = 110,
                CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xED, 0xEF, 0xF2)),
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xD0, 0xD3, 0xD8)),
                BorderThickness = new Thickness(1)
            };
            Canvas.SetLeft(pencil, 0);
            Canvas.SetTop(pencil, 24 + LegLength - 162);
            leg.Children.Add(pencil);

            var sheath = new Border
            {
                Width = 30,
                Height = 40,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x2E, 0x31, 0x38))
            };
            Canvas.SetLeft(sheath, 0);
            Canvas.SetTop(sheath, 24 + LegLength - 54);
            leg.Children.Add(sheath);

            leg.Children.Add(new Polygon
            {
                Points = new PointCollection
                {
                    new Point(15, 24 + LegLength),
                    new Point(6, 24 + LegLength - 18),
                    new Point(24, 24 + LegLength - 18)
                },
                Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x4A, 0x4E, 0x56))
            });
        }

        // 绕铰链点旋转：局部 (15,24) 对准容器里的铰链位置
        leg.RenderTransform = new RotateTransform { Angle = angle, CenterX = 15, CenterY = 24 };
        Canvas.SetLeft(leg, pivotX - 15);
        Canvas.SetTop(leg, PivotTop - 24);
        return leg;
    }

    /// <summary>把柄处的四向移动图标：白色四向箭头。</summary>
    private static Viewbox BuildMoveIcon()
    {
        var stroke = new SolidColorBrush(Microsoft.UI.Colors.White);
        var canvas = new Canvas { Width = 24, Height = 24 };
        void Add(double x1, double y1, double x2, double y2) => canvas.Children.Add(new Line
        {
            X1 = x1, Y1 = y1, X2 = x2, Y2 = y2,
            Stroke = stroke,
            StrokeThickness = 2.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        });
        Add(12, 3.5, 12, 20.5);
        Add(3.5, 12, 20.5, 12);
        Add(12, 3.5, 9, 6.5);
        Add(12, 3.5, 15, 6.5);
        Add(12, 20.5, 9, 17.5);
        Add(12, 20.5, 15, 17.5);
        Add(3.5, 12, 6.5, 9);
        Add(3.5, 12, 6.5, 15);
        Add(20.5, 12, 17.5, 9);
        Add(20.5, 12, 17.5, 15);
        return new Viewbox { Width = 20, Height = 20, Child = canvas };
    }
}
