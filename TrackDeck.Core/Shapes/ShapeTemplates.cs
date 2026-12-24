namespace TrackDeck.Core.Shapes;

/// <summary>
/// Built-in unistroke templates matching spec section 7 (origin top-left, +Y down):
/// circle (both CW and CCW from 8 start points), triangle, check, Z, L.
/// </summary>
public static class ShapeTemplates
{
    public static readonly string[] BuiltInNames = ["circle", "triangle", "check", "Z", "L"];

    public static IReadOnlyList<(string Name, ShapePoint[] Points)> CreateBuiltIns()
    {
        var list = new List<(string Name, ShapePoint[] Points)>();

        // Circle: 8 start points × 2 directions (CW & CCW) = 16 templates.
        const int segments = 48;
        for (int s = 0; s < 8; s++)
        {
            double startAngle = s * Math.PI / 4.0;
            list.Add(("circle", GenerateCircle(startAngle, clockwise: true, segments)));
            list.Add(("circle", GenerateCircle(startAngle, clockwise: false, segments)));
        }

        // Triangle (both directions from top apex so natural drawing works either way).
        ShapePoint apex = new(50, 0);
        ShapePoint bottomRight = new(100, 90);
        ShapePoint bottomLeft = new(0, 90);
        list.Add(("triangle", [apex, bottomLeft, bottomRight, apex]));
        list.Add(("triangle", [apex, bottomRight, bottomLeft, apex]));

        // Check mark: top-left dip -> bottom vertex -> upper-right tail.
        list.Add(("check", [new(0, 55), new(34, 92), new(100, 12)]));

        // Z: top-left -> top-right -> bottom-left -> bottom-right.
        list.Add(("Z", [new(0, 0), new(100, 0), new(0, 100), new(100, 100)]));

        // L: top-left -> bottom-left -> bottom-right.
        list.Add(("L", [new(0, 0), new(0, 100), new(90, 100)]));

        return list;
    }

    private static ShapePoint[] GenerateCircle(double startAngleRad, bool clockwise, int segments)
    {
        var pts = new ShapePoint[segments + 1];
        double dir = clockwise ? 1.0 : -1.0;
        for (int i = 0; i <= segments; i++)
        {
            double a = startAngleRad + dir * (2.0 * Math.PI * i / segments);
            pts[i] = new ShapePoint(50 + 50 * Math.Cos(a), 50 + 50 * Math.Sin(a));
        }
        return pts;
    }
}
