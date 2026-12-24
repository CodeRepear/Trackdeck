using TrackDeck.Core;
using TrackDeck.Core.Shapes;
using Xunit;

namespace TrackDeck.Tests;

public sealed class ShapeRecognitionTests
{
    [Fact]
    public void Circles_AtLeast18Of20NoisyVariedCircles_Recognized()
    {
        var recognizer = new DollarOneRecognizer();
        var rng = new Random(42);
        int matched = 0;

        for (int i = 0; i < 20; i++)
        {
            bool cw = i % 2 == 0;
            double startAngle = rng.NextDouble() * Math.PI * 2.0;
            double rx = 18.0 + rng.NextDouble() * 8.0;
            double ry = rx * (0.85 + rng.NextDouble() * 0.30); // slight oval wobble
            int count = 40;
            var pts = new List<TouchPoint>(count + 1);
            double len = 0;

            for (int k = 0; k <= count; k++)
            {
                double t = k / (double)count;
                double a = startAngle + (cw ? 1 : -1) * t * Math.PI * 2.0;
                double jitterX = (rng.NextDouble() - 0.5) * 2.0;
                double jitterY = (rng.NextDouble() - 0.5) * 2.0;
                double xMm = 60 + rx * Math.Cos(a) + jitterX;
                double yMm = 40 + ry * Math.Sin(a) + jitterY;
                var pt = new TouchPoint(xMm / 122.0, yMm / 77.0, xMm, yMm);
                if (pts.Count > 0)
                    len += Math.Sqrt(Math.Pow(pt.XMm - pts[^1].XMm, 2) + Math.Pow(pt.YMm - pts[^1].YMm, 2));
                pts.Add(pt);
            }

            var res = recognizer.Recognize(pts, len, scoreThreshold: 0.80, minStrokeLengthMm: 20.0);
            if (res.Matched && res.Name == "circle")
                matched++;
        }

        Assert.True(matched >= 18, $"Expected >= 18/20 circles matched, got {matched}/20");
    }

    [Fact]
    public void RandomScribbles_ZeroFalsePositives()
    {
        var recognizer = new DollarOneRecognizer();
        var rng = new Random(123);

        for (int trial = 0; trial < 30; trial++)
        {
            var pts = new List<TouchPoint>();
            double x = 30, y = 30, len = 0;
            for (int k = 0; k < 35; k++)
            {
                double nx = Math.Clamp(x + (rng.NextDouble() - 0.5) * 28.0, 5, 115);
                double ny = Math.Clamp(y + (rng.NextDouble() - 0.5) * 22.0, 5, 72);
                len += Math.Sqrt((nx - x) * (nx - x) + (ny - y) * (ny - y));
                x = nx;
                y = ny;
                pts.Add(new TouchPoint(x / 122.0, y / 77.0, x, y));
            }

            var res = recognizer.Recognize(pts, len, scoreThreshold: 0.80, minStrokeLengthMm: 20.0);
            Assert.False(res.Matched, $"Trial {trial} false-matched '{res.Name}' with score {res.Score:F3}");
        }
    }

    [Fact]
    public void BuiltInShapes_TriangleCheckZL_AllRecognized()
    {
        var recognizer = new DollarOneRecognizer();

        var triangle = ToTouchPoints([(60, 10), (35, 55), (85, 55), (60, 10)]);
        var check = ToTouchPoints([(25, 42), (42, 60), (76, 18)]);
        var z = ToTouchPoints([(30, 15), (75, 15), (30, 55), (75, 55)]);
        var l = ToTouchPoints([(35, 15), (35, 60), (70, 60)]);

        Assert.Equal("triangle", RecognizeWithLen(recognizer, triangle).Name);
        Assert.True(RecognizeWithLen(recognizer, triangle).Matched);

        Assert.Equal("check", RecognizeWithLen(recognizer, check).Name);
        Assert.True(RecognizeWithLen(recognizer, check).Matched);

        Assert.Equal("Z", RecognizeWithLen(recognizer, z).Name);
        Assert.True(RecognizeWithLen(recognizer, z).Matched);

        Assert.Equal("L", RecognizeWithLen(recognizer, l).Name);
        Assert.True(RecognizeWithLen(recognizer, l).Matched);
    }

    [Fact]
    public void ShortStroke_Under20Mm_Rejected()
    {
        var recognizer = new DollarOneRecognizer();
        var tinyCircle = Enumerable.Range(0, 25)
            .Select(i =>
            {
                double a = 2.0 * Math.PI * i / 24.0;
                double x = 50 + 2.5 * Math.Cos(a);
                double y = 40 + 2.5 * Math.Sin(a);
                return new TouchPoint(x / 122.0, y / 77.0, x, y);
            }).ToList();

        var res = RecognizeWithLen(recognizer, tinyCircle);
        Assert.False(res.Matched);
    }

    [Fact]
    public void LimitedRotation_CustomOppositeArrowsStayDistinct()
    {
        // Right-pointing chevron (>) vs left-pointing (<) must stay distinct because
        // rotation invariance is limited to ±30°.
        var rightSamples = Enumerable.Range(0, 3).Select(_ => new List<ShapeSamplePoint>
        {
            new() { X = 20, Y = 22 },
            new() { X = 65, Y = 36 },
            new() { X = 20, Y = 50 }
        }).ToList();

        var leftSamples = Enumerable.Range(0, 3).Select(_ => new List<ShapeSamplePoint>
        {
            new() { X = 65, Y = 22 },
            new() { X = 20, Y = 36 },
            new() { X = 65, Y = 50 }
        }).ToList();

        var recognizer = new DollarOneRecognizer(
        [
            new ShapeConfig
            {
                Name = "arrow-right",
                Action = new ActionConfig { Type = "media", Command = "next" },
                Samples = rightSamples
            },
            new ShapeConfig
            {
                Name = "arrow-left",
                Action = new ActionConfig { Type = "media", Command = "previous" },
                Samples = leftSamples
            }
        ]);

        var leftDrawn = ToTouchPoints([(65, 22), (20, 36), (65, 50)]);
        var leftRes = RecognizeWithLen(recognizer, leftDrawn);
        Assert.True(leftRes.Matched);
        Assert.Equal("arrow-left", leftRes.Name);

        // Slight 20° tilt SHOULD still match arrow-right.
        double rad = 20.0 * Math.PI / 180.0;
        var tiltedRight = RotatePoints([(20, 22), (65, 36), (20, 50)], rad);
        var tiltedRes = RecognizeWithLen(recognizer, ToTouchPoints(tiltedRight));
        Assert.True(tiltedRes.Matched);
        Assert.Equal("arrow-right", tiltedRes.Name);

        // Removing arrow-left confirms opposite arrow does NOT fall back to matching arrow-right.
        recognizer.ReloadCustomTemplates(
        [
            new ShapeConfig
            {
                Name = "arrow-right",
                Action = new ActionConfig { Type = "media", Command = "next" },
                Samples = rightSamples
            }
        ]);
        var oppositeOnly = RecognizeWithLen(recognizer, leftDrawn);
        Assert.NotEqual("arrow-right", oppositeOnly.Matched ? oppositeOnly.Name : null);
    }

    private static List<TouchPoint> ToTouchPoints(IEnumerable<(double x, double y)> pts) =>
        pts.Select(p => new TouchPoint(p.x / 122.0, p.y / 77.0, p.x, p.y)).ToList();

    private static (double x, double y)[] RotatePoints((double x, double y)[] pts, double rad)
    {
        double cx = pts.Average(p => p.x);
        double cy = pts.Average(p => p.y);
        return pts.Select(p =>
        {
            double dx = p.x - cx, dy = p.y - cy;
            return (cx + dx * Math.Cos(rad) - dy * Math.Sin(rad), cy + dx * Math.Sin(rad) + dy * Math.Cos(rad));
        }).ToArray();
    }

    private static ShapeMatchResult RecognizeWithLen(DollarOneRecognizer r, IReadOnlyList<TouchPoint> pts)
    {
        double len = 0;
        for (int i = 1; i < pts.Count; i++)
            len += Math.Sqrt(Math.Pow(pts[i].XMm - pts[i - 1].XMm, 2) + Math.Pow(pts[i].YMm - pts[i - 1].YMm, 2));
        return r.Recognize(pts, len);
    }
}
