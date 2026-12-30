using Microsoft.UI.Xaml.Media;

namespace ClassDock;

/// <summary>几何图形类型。DashedArrow/DashedLine 保留用于兼容旧笔迹，新界面通过线型设置虚线。</summary>
public enum ShapeKind
{
    None,
    Line,
    Arrow,
    DashedArrow,
    DashedLine,
    Rectangle,
    RoundedRectangle,
    Triangle,
    RightTriangle,
    Circle,
    Ellipse,
    Parallelogram,
    Diamond,
    Trapezoid,
    RegularPolygon,
    Arc,
    Sector,
    Cube,
    Cuboid,
    Cylinder,
    Cone,
    Prism,
    Pyramid,
    CoordinateAxes,
    NumberAxis,
    CoordinateGrid,
    PointMarker,
    Parabola,
    SineCurve,
    CosineCurve,
    TangentCurve,
    InverseProportion,
    Hyperbola,
    ExponentialCurve,
    LogarithmCurve,
    FunctionPlot
}

/// <summary>曲线类图形：有的会画成两段（主段 + 次段），次段借用「隐藏棱」那条伴生折线。</summary>
internal static class ShapeBranches
{
    /// <summary>需要第二条折线的图形（反比例、双曲线）。</summary>
    public static bool HasSecondBranch(ShapeKind kind)
        => kind is ShapeKind.InverseProportion or ShapeKind.Hyperbola;
}

/// <summary>几何轮廓线型。</summary>
public enum ShapeLineStyle
{
    Solid,
    Dash,
    Dot
}

internal static class GeometryShapeStyle
{
    /// <summary>几何图形与橡皮擦断后的片段共用同一份虚线定义。
    /// 点线采用“线 + 点”交替（类似 Word 分隔符），而不是纯圆点。</summary>
    public static DoubleCollection? DashArray(ShapeKind kind, ShapeLineStyle style)
    {
        if (kind is ShapeKind.DashedArrow or ShapeKind.DashedLine) return [3, 2];
        return style switch
        {
            ShapeLineStyle.Dash => [4, 3],
            ShapeLineStyle.Dot => [5, 2, 1, 2],
            _ => null
        };
    }
}
