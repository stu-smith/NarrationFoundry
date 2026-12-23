using System.Windows;
using System.Windows.Media;

namespace NarrationFoundry.App.Controls;

/// <summary>
/// Small flags for the voice lists, drawn rather than emoji: WPF draws emoji in one colour, and Windows has no flag
/// emoji at all (they show as two letters). Simplified to read at 18×12.
/// </summary>
public static class Flags
{
    private const double W = 18, H = 12;
    private static readonly Dictionary<string, ImageSource?> Cache = [];

    /// <summary>The flag for an ISO 3166 country code, or null for one it doesn't know.</summary>
    public static ImageSource? For(string? country)
    {
        if (country is null) return null;
        if (Cache.TryGetValue(country, out var image)) return image;
        image = Draw(country) is { } drawing ? Freeze(new DrawingImage(drawing)) : null;
        Cache[country] = image;
        return image;
    }

    private static DrawingGroup? Draw(string country)
    {
        var g = new DrawingGroup();
        switch (country)
        {
            case "US":
                for (int i = 0; i < 7; i++) Rect(g, i % 2 == 0 ? "#B22234" : "#FFFFFF", 0, i * H / 7, W, H / 7 + 0.05);
                Rect(g, "#3C3B6E", 0, 0, W * 0.42, H * 4 / 7);
                for (int r = 0; r < 3; r++)
                for (int c = 0; c < 4; c++)
                    Dot(g, "#FFFFFF", 1.1 + c * 1.9 + (r % 2) * 0.6, 1.1 + r * 2.1, 0.38);
                break;
            case "GB":
                Rect(g, "#012169", 0, 0, W, H);
                Line(g, "#FFFFFF", 2.4, (0, 0), (W, H));
                Line(g, "#FFFFFF", 2.4, (0, H), (W, 0));
                Line(g, "#C8102E", 0.9, (0, 0), (W, H));
                Line(g, "#C8102E", 0.9, (0, H), (W, 0));
                Rect(g, "#FFFFFF", 0, H / 2 - 2, W, 4);
                Rect(g, "#FFFFFF", W / 2 - 2, 0, 4, H);
                Rect(g, "#C8102E", 0, H / 2 - 1.2, W, 2.4);
                Rect(g, "#C8102E", W / 2 - 1.2, 0, 2.4, H);
                break;
            case "CN":
                Rect(g, "#EE1C25", 0, 0, W, H);
                Star(g, "#FFFF00", 3.2, 3.2, 2.2);
                foreach (var (x, y) in new[] { (6.2, 1.2), (7.3, 2.5), (7.3, 4.1), (6.2, 5.3) }) Star(g, "#FFFF00", x, y, 0.7);
                break;
            case "JP":
                Rect(g, "#FFFFFF", 0, 0, W, H);
                Dot(g, "#BC002D", W / 2, H / 2, 3.6);
                break;
            case "KR":
                Rect(g, "#FFFFFF", 0, 0, W, H);
                Taeguk(g, W / 2, H / 2, 3.1);
                foreach (var (x, y, a) in new[] { (3.2, 2.4, 33.7), (14.8, 9.6, 33.7), (14.8, 2.4, -33.7), (3.2, 9.6, -33.7) })
                {
                    var bars = new DrawingGroup { Transform = new RotateTransform(a, x, y) };
                    for (int i = -1; i <= 1; i++) Rect(bars, "#000000", x + i * 0.85 - 0.3, y - 1.6, 0.6, 3.2);
                    g.Children.Add(bars);
                }
                break;
            case "DE": Bands(g, horizontal: true, "#000000", "#DD0000", "#FFCE00"); break;
            case "RU": Bands(g, horizontal: true, "#FFFFFF", "#0039A6", "#D52B1E"); break;
            case "FR": Bands(g, horizontal: false, "#0055A4", "#FFFFFF", "#EF4135"); break;
            case "IT": Bands(g, horizontal: false, "#009246", "#FFFFFF", "#CE2B37"); break;
            case "ES":
                Rect(g, "#AA151B", 0, 0, W, H);
                Rect(g, "#F1BF00", 0, H / 4, W, H / 2);
                break;
            case "PT":
                Rect(g, "#FF0000", 0, 0, W, H);
                Rect(g, "#006600", 0, 0, W * 0.4, H);
                Dot(g, "#FFCC00", W * 0.4, H / 2, 2.6);
                break;
            default:
                return null;
        }
        // A hairline edge, so white flags show against a white background.
        g.Children.Add(new GeometryDrawing(null, Freeze(new Pen(Brush("#40000000"), 0.5)), new RectangleGeometry(new Rect(0.25, 0.25, W - 0.5, H - 0.5))));
        g.ClipGeometry = new RectangleGeometry(new Rect(0, 0, W, H), 1.5, 1.5);
        return g;
    }

    private static void Bands(DrawingGroup g, bool horizontal, params string[] colors)
    {
        for (int i = 0; i < colors.Length; i++)
            if (horizontal) Rect(g, colors[i], 0, i * H / colors.Length, W, H / colors.Length + 0.05);
            else Rect(g, colors[i], i * W / colors.Length, 0, W / colors.Length + 0.05, H);
    }

    private static void Taeguk(DrawingGroup g, double cx, double cy, double r)
    {
        Dot(g, "#003478", cx, cy, r);
        // The red upper half, with the swirl: a small red circle on the left, a small blue one on the right.
        var top = new PathGeometry([new PathFigure(new Point(cx - r, cy),
            [new ArcSegment(new Point(cx + r, cy), new Size(r, r), 0, false, SweepDirection.Clockwise, true)], true)]);
        g.Children.Add(new GeometryDrawing(Brush("#CD2E3A"), null, top));
        Dot(g, "#CD2E3A", cx - r / 2, cy, r / 2);
        Dot(g, "#003478", cx + r / 2, cy, r / 2);
    }

    private static void Star(DrawingGroup g, string color, double cx, double cy, double r)
    {
        var points = Enumerable.Range(0, 10).Select(i =>
        {
            double a = -Math.PI / 2 + i * Math.PI / 5, d = i % 2 == 0 ? r : r * 0.4;
            return new Point(cx + d * Math.Cos(a), cy + d * Math.Sin(a));
        }).ToList();
        var figure = new PathFigure(points[0], [new PolyLineSegment(points.Skip(1), true)], true);
        g.Children.Add(new GeometryDrawing(Brush(color), null, new PathGeometry([figure])));
    }

    private static void Rect(DrawingGroup g, string color, double x, double y, double w, double h) =>
        g.Children.Add(new GeometryDrawing(Brush(color), null, new RectangleGeometry(new Rect(x, y, w, h))));

    private static void Dot(DrawingGroup g, string color, double cx, double cy, double r) =>
        g.Children.Add(new GeometryDrawing(Brush(color), null, new EllipseGeometry(new Point(cx, cy), r, r)));

    private static void Line(DrawingGroup g, string color, double thickness, (double X, double Y) from, (double X, double Y) to) =>
        g.Children.Add(new GeometryDrawing(null, Freeze(new Pen(Brush(color), thickness)),
                                           new LineGeometry(new Point(from.X, from.Y), new Point(to.X, to.Y))));

    private static SolidColorBrush Brush(string color) => Freeze(new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)));

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
