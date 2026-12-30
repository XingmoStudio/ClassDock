using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace ClassDock;

/// <summary>几何卡片的数据与缩略轮廓。</summary>
public sealed class GeometryShapeOption
{
    public GeometryShapeOption(ShapeKind kind, string name)
    {
        Kind = kind;
        Name = name;
        IconPoints = BuildIcon(kind);
    }

    public ShapeKind Kind { get; }
    public string Name { get; }
    public PointCollection IconPoints { get; }

    private static PointCollection BuildIcon(ShapeKind kind)
    {
        var (a, b) = kind switch
        {
            ShapeKind.Circle => (new Point(16, 16), new Point(27, 16)),
            ShapeKind.Line or ShapeKind.Arrow => (new Point(4, 26), new Point(28, 6)),
            ShapeKind.CoordinateAxes => (new Point(4, 27), new Point(28, 4)),
            ShapeKind.Cube or ShapeKind.Cuboid or ShapeKind.Cylinder or ShapeKind.Cone
                or ShapeKind.Prism or ShapeKind.Pyramid
                => (new Point(5, 4), new Point(27, 28)),
            _ => (new Point(4, 4), new Point(28, 28))
        };
        var points = new PointCollection();
        foreach (var point in AnnotationCanvasWindow.BuildShapePoints(kind, a, b)) points.Add(point);
        return points;
    }
}

/// <summary>批注与白板共用的几何分类、粗细和线型面板。</summary>
public sealed partial class GeometryPanel : UserControl
{
    public GeometryPanel()
    {
        InitializeComponent();
        CommonShapeGrid.SelectedItem = CommonShapes[0];
        ThicknessText.Text = ((int)Thickness).ToString();
        // 默认 f(x)=sin(x)，保证未输入时「函数图像」也有内容可画
        FunctionFormula.TryApply(FunctionInput.Text, out _);
        PanelRoot.Loaded += (_, _) => AdaptToHost();
        PanelRoot.SizeChanged += (_, _) => AdaptToHost();
    }

    /// <summary>面板宽度跟随宿主窗口自适应，小窗口下也不会被裁掉。</summary>
    private void AdaptToHost()
    {
        double available = XamlRoot?.Size.Width ?? 0;
        if (available <= 0) return;
        double width = Math.Clamp(available * 0.52, 380, 620);
        if (Math.Abs(PanelRoot.Width - width) < 1) return;
        PanelRoot.Width = width;
    }

    public event EventHandler? SettingsChanged;

    /// <summary>选中具体图形后通知宿主收起细节面板；调整粗细或线型不触发。</summary>
    public event EventHandler? ShapeSelected;

    public ShapeKind SelectedShape { get; private set; } = ShapeKind.Line;
    public double Thickness { get; private set; } = 3;
    public ShapeLineStyle LineStyle { get; private set; } = ShapeLineStyle.Solid;
    public int PolygonSides { get; private set; } = 4;

    public GeometryShapeOption[] CommonShapes { get; } =
    [
        new(ShapeKind.Line, "直线"),
        new(ShapeKind.Arrow, "箭头"),
        new(ShapeKind.Rectangle, "矩形"),
        new(ShapeKind.RoundedRectangle, "圆角矩形"),
        new(ShapeKind.Circle, "圆"),
        new(ShapeKind.Ellipse, "椭圆"),
        new(ShapeKind.Triangle, "三角形"),
        new(ShapeKind.RightTriangle, "直角三角形"),
        new(ShapeKind.Parallelogram, "平行四边形"),
        new(ShapeKind.Diamond, "菱形"),
        new(ShapeKind.Trapezoid, "梯形"),
        new(ShapeKind.RegularPolygon, "正六边形"),
        new(ShapeKind.Arc, "圆弧"),
        new(ShapeKind.Sector, "扇形")
    ];

    public GeometryShapeOption[] SolidShapes { get; } =
    [
        new(ShapeKind.Cube, "正方体"),
        new(ShapeKind.Cuboid, "长方体"),
        new(ShapeKind.Cylinder, "圆柱"),
        new(ShapeKind.Cone, "圆锥"),
        new(ShapeKind.Prism, "棱柱"),
        new(ShapeKind.Pyramid, "棱锥")
    ];

    public GeometryShapeOption[] CoordinateShapes { get; } =
    [
        new(ShapeKind.NumberAxis, "数轴"),
        new(ShapeKind.CoordinateAxes, "坐标系"),
        new(ShapeKind.Parabola, "抛物线"),
        new(ShapeKind.InverseProportion, "反比例"),
        new(ShapeKind.Hyperbola, "双曲线"),
        new(ShapeKind.SineCurve, "正弦"),
        new(ShapeKind.CosineCurve, "余弦"),
        new(ShapeKind.TangentCurve, "正切"),
        new(ShapeKind.ExponentialCurve, "指数"),
        new(ShapeKind.LogarithmCurve, "对数")
    ];

    /// <summary>输入自定义函数并校验通过后请求宿主直接把图画到画布中央。</summary>
    public event EventHandler? FunctionPlotRequested;

    /// <summary>自定义函数：SharpMath 校验通过后切到「函数图像」并立即请求绘制。</summary>
    private void OnApplyFunctionClick(object sender, RoutedEventArgs e)
    {
        if (!FunctionFormula.TryApply(FunctionInput.Text, out string error))
        {
            FunctionError.Text = error;
            FunctionError.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            return;
        }
        FunctionError.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        SelectedShape = ShapeKind.FunctionPlot;
        foreach (var grid in new[] { CommonShapeGrid, SolidShapeGrid, CoordinateShapeGrid }) grid.SelectedItem = null;
        PrismSidesRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
        FunctionPlotRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnShapeItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not GeometryShapeOption option || sender is not GridView selectedGrid) return;
        SelectedShape = option.Kind;
        foreach (var grid in new[] { CommonShapeGrid, SolidShapeGrid, CoordinateShapeGrid })
        {
            if (!ReferenceEquals(grid, selectedGrid)) grid.SelectedItem = null;
        }
        selectedGrid.SelectedItem = option;
        PrismSidesRow.Visibility = option.Kind is ShapeKind.Prism or ShapeKind.Pyramid
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;
        PrismSidesLabel.Text = option.Kind == ShapeKind.Prism ? "正棱柱" : "正棱锥";
        SettingsChanged?.Invoke(this, EventArgs.Empty);
        ShapeSelected?.Invoke(this, EventArgs.Empty);
    }

    private void OnThicknessChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        Thickness = e.NewValue;
        if (ThicknessText is not null) ThicknessText.Text = ((int)Thickness).ToString();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnLineStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LineStyleChoices.SelectedItem is not RadioButton { Tag: string tag }) return;
        LineStyle = Enum.TryParse(tag, out ShapeLineStyle style) ? style : ShapeLineStyle.Solid;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnPolygonSidesChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PolygonSidesChoices.SelectedItem is not RadioButton { Content: string text }
            || !int.TryParse(text, out int sides)) return;
        PolygonSides = sides;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }
}
