using Windows.Foundation;

namespace ClassDock;

/// <summary>
/// 立体图形的「实线可见轮廓 / 虚线隐藏棱」拆分，白板与屏幕批注共用同一套算法。
/// delta 为带符号高度：负值表示向上生长（正立），正值表示向下生长（倒立）。
/// </summary>
internal static class GeometrySolidParts
{
    public const double MinHeight = 8;

    public static (List<Point> Visible, List<Point> Hidden) Build(
        ShapeKind kind, IReadOnlyList<Point> basePoints, double delta, int sides)
    {
        var ring = basePoints.ToList();
        if (ring.Count > 2 && Distance(ring[0], ring[^1]) < 0.01) ring.RemoveAt(ring.Count - 1);
        var visible = new List<Point>();
        var hidden = new List<Point>();
        if (ring.Count < 2)
        {
            visible.AddRange(ring);
            return (visible, hidden);
        }

        bool upright = delta < 0;
        if (kind is ShapeKind.Cylinder or ShapeKind.Cone)
            BuildRoundParts(kind, ring, delta, upright, visible, hidden);
        else if (kind == ShapeKind.Pyramid)
            BuildPyramidParts(ring, delta, upright, visible, hidden);
        else
            BuildPrismParts(ring, delta, upright, visible, hidden);
        return (visible, hidden);
    }

    /// <summary>正方体锁定用的边长：取底面上最靠近观察者的一条棱。</summary>
    public static double CubeEdgeLength(IReadOnlyList<Point> basePoints)
    {
        double best = 0, bestSum = double.MinValue;
        for (int i = 0; i < basePoints.Count - 1; i++)
        {
            double sum = basePoints[i].Y + basePoints[i + 1].Y;
            if (sum <= bestSum) continue;
            bestSum = sum;
            best = Distance(basePoints[i], basePoints[i + 1]);
        }
        return Math.Max(MinHeight, best);
    }

    /// <summary>棱柱/长方体/正方体：隐藏角的两条底棱与它向上的侧棱画虚线，其余全部实线。</summary>
    private static void BuildPrismParts(List<Point> ring, double delta, bool upright,
        List<Point> visible, List<Point> hidden)
    {
        int n = ring.Count;
        var lower = upright ? ring : ring.Select(p => new Point(p.X, p.Y + delta)).ToList();
        var upper = upright ? ring.Select(p => new Point(p.X, p.Y + delta)).ToList() : ring;
        int k = FarHiddenIndex(ring);

        hidden.Add(lower[k]);
        hidden.Add(lower[(k + 1) % n]);
        hidden.Add(lower[k]);
        hidden.Add(lower[(k - 1 + n) % n]);
        hidden.Add(lower[k]);
        hidden.Add(upper[k]);

        // 底圈绕开隐藏角 → 顶圈一整圈 → 其余每条侧棱（都是沿已有棱重描，不会多出线）
        for (int step = 1; step <= n - 1; step++) visible.Add(lower[(k + step) % n]);
        int topStart = (k + n - 1) % n;
        visible.Add(upper[topStart]);
        for (int step = 1; step <= n; step++) visible.Add(upper[(topStart + step) % n]);
        for (int step = 1; step <= n - 1; step++)
        {
            int index = (topStart + step) % n;
            visible.Add(upper[index]);
            if (index == k) continue;
            visible.Add(lower[index]);
            visible.Add(upper[index]);
        }
    }

    /// <summary>棱锥：正立时隐藏角的两条底棱与对应侧棱画虚线；倒立时底面朝上，全部实线。</summary>
    private static void BuildPyramidParts(List<Point> ring, double delta, bool upright,
        List<Point> visible, List<Point> hidden)
    {
        int n = ring.Count;
        double cx = ring.Average(p => p.X), cy = ring.Average(p => p.Y);
        var apex = new Point(cx, cy + delta);

        if (!upright)
        {
            for (int i = 0; i < n; i++) visible.Add(ring[i]);
            visible.Add(ring[0]);
            for (int i = 0; i < n; i++)
            {
                visible.Add(apex);
                visible.Add(ring[i]);
            }
            return;
        }

        int k = FarHiddenIndex(ring);
        hidden.Add(ring[k]);
        hidden.Add(ring[(k + 1) % n]);
        hidden.Add(ring[k]);
        hidden.Add(ring[(k - 1 + n) % n]);
        hidden.Add(ring[k]);
        hidden.Add(apex);

        for (int step = 1; step <= n - 1; step++) visible.Add(ring[(k + step) % n]);
        visible.Add(apex);
        for (int step = n - 2; step >= 1; step--)
        {
            visible.Add(ring[(k + step) % n]);
            visible.Add(apex);
        }
    }

    /// <summary>圆柱/圆锥：下方底的背面半圈被挡住画虚线；正立圆锥的底面同样只留前半圈实线。</summary>
    private static void BuildRoundParts(ShapeKind kind, List<Point> ring, double delta,
        bool upright, List<Point> visible, List<Point> hidden)
    {
        double minX = ring.Min(p => p.X), maxX = ring.Max(p => p.X);
        double minY = ring.Min(p => p.Y), maxY = ring.Max(p => p.Y);
        double cx = (minX + maxX) / 2, cy = (minY + maxY) / 2;
        double rx = Math.Max(2, (maxX - minX) / 2), ry = Math.Max(2, (maxY - minY) / 2);
        var baseCenter = new Point(cx, cy);
        var apex = new Point(cx, cy + delta);

        if (kind == ShapeKind.Cone)
        {
            var left = new Point(cx - rx, cy);
            var right = new Point(cx + rx, cy);
            if (upright)
            {
                visible.Add(left);
                visible.Add(apex);
                visible.Add(right);
                visible.AddRange(EllipseArc(baseCenter, rx, ry, 0, 180));
                hidden.AddRange(EllipseArc(baseCenter, rx, ry, 180, 360));
            }
            else
            {
                // 倒立圆锥：底面朝上完整可见，母线全部实线
                visible.AddRange(EllipseArc(baseCenter, rx, ry, 0, 360));
                visible.Add(apex);
                visible.Add(left);
            }
            return;
        }

        var lowerCenter = upright ? baseCenter : new Point(cx, cy + delta);
        var upperCenter = upright ? new Point(cx, cy + delta) : baseCenter;
        // 顶面整椭圆 → 右侧母线 → 底面可见的前半圈 → 左侧母线
        visible.Add(new Point(cx + rx, upperCenter.Y));
        visible.AddRange(EllipseArc(upperCenter, rx, ry, 0, 360));
        visible.Add(new Point(cx + rx, lowerCenter.Y));
        visible.AddRange(EllipseArc(lowerCenter, rx, ry, 0, 180));
        visible.Add(new Point(cx - rx, upperCenter.Y));
        hidden.AddRange(EllipseArc(lowerCenter, rx, ry, 180, 360));
    }

    /// <summary>底面上最靠后的顶点（先取最小 Y，同高时取更左的一个）。</summary>
    private static int FarHiddenIndex(IReadOnlyList<Point> ring)
    {
        int best = 0;
        for (int i = 1; i < ring.Count; i++)
        {
            if (ring[i].Y < ring[best].Y - 0.01) best = i;
            else if (Math.Abs(ring[i].Y - ring[best].Y) <= 0.01 && ring[i].X < ring[best].X) best = i;
        }
        return best;
    }

    private static List<Point> EllipseArc(Point center, double rx, double ry, double fromDeg, double toDeg)
    {
        int steps = Math.Max(8, (int)(Math.Abs(toDeg - fromDeg) / 5));
        var points = new List<Point>(steps + 1);
        for (int i = 0; i <= steps; i++)
        {
            double t = (fromDeg + (toDeg - fromDeg) * i / steps) * Math.PI / 180;
            points.Add(new Point(center.X + rx * Math.Cos(t), center.Y + ry * Math.Sin(t)));
        }
        return points;
    }

    private static double Distance(Point a, Point b)
        => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
