namespace TrackDeck.Core.Shapes;

public readonly record struct ShapePoint(double X, double Y);

public readonly record struct ShapeMatchResult(
    bool Matched,
    string? Name,
    double Score,
    double PathLengthMm,
    string Reason);

internal sealed record NormalizedTemplate(string Name, ShapePoint[] Points, bool IsCustom);

/// <summary>
/// $1 Unistroke recognizer (Wobbrock et al., 2007) with rotation invariance limited
/// to ±30° so directional gestures (e.g. arrows) stay distinct.
/// </summary>
public sealed class DollarOneRecognizer
{
    public const int NumPoints = 64;
    public const double SquareSize = 250.0;
    public static readonly double HalfDiagonal = 0.5 * Math.Sqrt(SquareSize * SquareSize + SquareSize * SquareSize);
    public static readonly double MaxAngleRad = Math.PI / 6.0; // ±30°
    public static readonly double AnglePrecisionRad = 2.0 * Math.PI / 180.0;
    private static readonly double Phi = 0.5 * (-1.0 + Math.Sqrt(5.0)); // Golden ratio

    private readonly List<NormalizedTemplate> _templates = [];

    public DollarOneRecognizer(IEnumerable<ShapeConfig>? customShapes = null)
    {
        LoadBuiltInTemplates();
        if (customShapes is not null)
            LoadCustomTemplates(customShapes);
    }

    public void ReloadCustomTemplates(IEnumerable<ShapeConfig> shapes)
    {
        _templates.RemoveAll(t => t.IsCustom);
        LoadCustomTemplates(shapes);
    }

    private void LoadBuiltInTemplates()
    {
        foreach (var (name, rawPoints) in ShapeTemplates.CreateBuiltIns())
        {
            _templates.Add(new NormalizedTemplate(name, Normalize(rawPoints), IsCustom: false));
        }
    }

    private void LoadCustomTemplates(IEnumerable<ShapeConfig> shapes)
    {
        foreach (var shape in shapes)
        {
            if (string.IsNullOrWhiteSpace(shape.Name) || shape.Samples is null || shape.Samples.Count < 3)
                continue;

            foreach (var sample in shape.Samples)
            {
                if (sample.Count < 3)
                    continue;
                var pts = sample.Select(p => new ShapePoint(p.X, p.Y)).ToArray();
                if (PathLength(pts) < 1e-3)
                    continue;
                _templates.Add(new NormalizedTemplate(shape.Name.Trim(), Normalize(pts), IsCustom: true));
            }
        }
    }

    public ShapeMatchResult Recognize(
        IReadOnlyList<TouchPoint> strokePointsMm,
        double pathLengthMm,
        double scoreThreshold = 0.80,
        double minStrokeLengthMm = 20.0)
    {
        if (pathLengthMm < minStrokeLengthMm)
            return new ShapeMatchResult(false, null, 0.0, pathLengthMm, $"Too short ({pathLengthMm:F0} mm < {minStrokeLengthMm:F0} mm)");

        if (strokePointsMm.Count < 3)
            return new ShapeMatchResult(false, null, 0.0, pathLengthMm, "No match");

        var raw = new ShapePoint[strokePointsMm.Count];
        for (int i = 0; i < strokePointsMm.Count; i++)
            raw[i] = new ShapePoint(strokePointsMm[i].XMm, strokePointsMm[i].YMm);

        return RecognizePoints(raw, pathLengthMm, scoreThreshold, minStrokeLengthMm);
    }

    public ShapeMatchResult RecognizePoints(
        IReadOnlyList<ShapePoint> rawPoints,
        double pathLengthMm,
        double scoreThreshold = 0.80,
        double minStrokeLengthMm = 20.0)
    {
        if (pathLengthMm < minStrokeLengthMm || rawPoints.Count < 3)
            return new ShapeMatchResult(false, null, 0.0, pathLengthMm, "No match");

        var candidate = Normalize(rawPoints);

        double bestDistance = double.MaxValue;
        string? bestName = null;

        foreach (var tpl in _templates)
        {
            double d = DistanceAtBestAngle(candidate, tpl.Points, -MaxAngleRad, MaxAngleRad, AnglePrecisionRad);
            if (d < bestDistance)
            {
                bestDistance = d;
                bestName = tpl.Name;
            }
        }

        double score = Math.Max(0.0, 1.0 - bestDistance / HalfDiagonal);
        if (bestName is not null && score >= scoreThreshold)
            return new ShapeMatchResult(true, bestName, score, pathLengthMm, "Matched");

        return new ShapeMatchResult(false, bestName, score, pathLengthMm, "No match");
    }

    public static ShapePoint[] Normalize(IReadOnlyList<ShapePoint> points)
    {
        var resampled = Resample(points, NumPoints);
        // Do NOT subtract indicative angle so orientation is preserved;
        // rotation invariance is enforced explicitly within ±30° via Golden Section Search.
        var scaled = ScaleUniform(resampled, SquareSize);
        return TranslateToOrigin(scaled);
    }

    public static ShapePoint[] Resample(IReadOnlyList<ShapePoint> input, int n)
    {
        double totalLen = PathLength(input);
        if (totalLen <= 1e-6 || input.Count == 0)
        {
            var fallback = new ShapePoint[n];
            if (input.Count > 0)
                Array.Fill(fallback, input[0]);
            return fallback;
        }

        double interval = totalLen / (n - 1);
        double accum = 0.0;

        var work = new List<ShapePoint>(input);
        var result = new List<ShapePoint>(n) { work[0] };

        for (int i = 1; i < work.Count; i++)
        {
            double d = Distance(work[i - 1], work[i]);
            if (accum + d >= interval)
            {
                double t = (interval - accum) / d;
                var q = new ShapePoint(
                    work[i - 1].X + t * (work[i].X - work[i - 1].X),
                    work[i - 1].Y + t * (work[i].Y - work[i - 1].Y));
                result.Add(q);
                work.Insert(i, q);
                accum = 0.0;
            }
            else
            {
                accum += d;
            }
        }

        while (result.Count < n)
            result.Add(work[^1]);

        if (result.Count > n)
            result.RemoveRange(n, result.Count - n);

        return result.ToArray();
    }

    private static ShapePoint[] ScaleUniform(ShapePoint[] points, double size)
    {
        double minX = double.MaxValue, maxX = double.MinValue;
        double minY = double.MaxValue, maxY = double.MinValue;

        foreach (var p in points)
        {
            if (p.X < minX) minX = p.X;
            if (p.X > maxX) maxX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Y > maxY) maxY = p.Y;
        }

        double span = Math.Max(maxX - minX, maxY - minY);
        if (span <= 1e-6)
            return points.ToArray();

        double scale = size / span;
        var result = new ShapePoint[points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            result[i] = new ShapePoint(
                (points[i].X - minX) * scale,
                (points[i].Y - minY) * scale);
        }
        return result;
    }

    private static ShapePoint[] TranslateToOrigin(ShapePoint[] points)
    {
        double cx = 0.0, cy = 0.0;
        foreach (var p in points)
        {
            cx += p.X;
            cy += p.Y;
        }
        cx /= points.Length;
        cy /= points.Length;

        var result = new ShapePoint[points.Length];
        for (int i = 0; i < points.Length; i++)
            result[i] = new ShapePoint(points[i].X - cx, points[i].Y - cy);
        return result;
    }

    private static double DistanceAtBestAngle(ShapePoint[] candidate, ShapePoint[] template, double a, double b, double threshold)
    {
        double x1 = Phi * a + (1.0 - Phi) * b;
        double f1 = DistanceAtAngle(candidate, template, x1);
        double x2 = (1.0 - Phi) * a + Phi * b;
        double f2 = DistanceAtAngle(candidate, template, x2);

        while (Math.Abs(b - a) > threshold)
        {
            if (f1 < f2)
            {
                b = x2;
                x2 = x1;
                f2 = f1;
                x1 = Phi * a + (1.0 - Phi) * b;
                f1 = DistanceAtAngle(candidate, template, x1);
            }
            else
            {
                a = x1;
                x1 = x2;
                f1 = f2;
                x2 = (1.0 - Phi) * a + Phi * b;
                f2 = DistanceAtAngle(candidate, template, x2);
            }
        }

        return Math.Min(f1, f2);
    }

    private static double DistanceAtAngle(ShapePoint[] points, ShapePoint[] template, double angleRad)
    {
        double cos = Math.Cos(angleRad);
        double sin = Math.Sin(angleRad);

        double sum = 0.0;
        for (int i = 0; i < points.Length; i++)
        {
            double rx = points[i].X * cos - points[i].Y * sin;
            double ry = points[i].X * sin + points[i].Y * cos;
            double dx = rx - template[i].X;
            double dy = ry - template[i].Y;
            sum += Math.Sqrt(dx * dx + dy * dy);
        }

        return sum / points.Length;
    }

    public static double PathLength(IReadOnlyList<ShapePoint> points)
    {
        double sum = 0.0;
        for (int i = 1; i < points.Count; i++)
            sum += Distance(points[i - 1], points[i]);
        return sum;
    }

    private static double Distance(ShapePoint a, ShapePoint b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
