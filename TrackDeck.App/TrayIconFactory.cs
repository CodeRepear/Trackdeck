using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace TrackDeck.App;

internal static class TrayIconFactory
{
    public static Icon CreatePadIcon(Color borderColor, Color fillColor, Color accentDot)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgPath = CreateRoundedRect(new RectangleF(2, 6, 28, 20), 4);
            using var fillBrush = new SolidBrush(fillColor);
            using var borderPen = new Pen(borderColor, 2.2f);
            g.FillPath(fillBrush, bgPath);
            g.DrawPath(borderPen, bgPath);

            // Subtle side edge indicators representing sliders.
            using var edgePen = new Pen(accentDot, 2.0f);
            g.DrawLine(edgePen, 6, 10, 6, 22);
            g.DrawLine(edgePen, 26, 10, 26, 22);

            // Center dot representing finger / mode indicator.
            using var dotBrush = new SolidBrush(accentDot);
            g.FillEllipse(dotBrush, 13, 13, 6, 6);
        }

        nint hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath CreateRoundedRect(RectangleF bounds, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(nint hIcon);
}
