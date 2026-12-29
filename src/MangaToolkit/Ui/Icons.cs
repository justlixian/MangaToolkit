using System.Windows;
using System.Windows.Media;
using MangaToolkit.Ui;

namespace MangaToolkit.Ui;

/// <summary>Draws the stroke icons of <see cref="IconShapes"/> (was the painting half of ui/icons.py).</summary>
public static class Icons
{
    private static readonly Dictionary<(string Name, string Color, double Width), ImageSource> Cache = new();

    /// <summary>The icon as a vector image on a 24-unit grid; show it in an Image of any size.</summary>
    public static ImageSource Get(string name, string colorHex, double strokeWidth = 2.0)
    {
        var key = (name, colorHex, strokeWidth);
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var cached)) return cached;
        }

        var pen = new Pen(ThemeResources.Brush(colorHex), strokeWidth)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        pen.Freeze();

        var group = new DrawingGroup();
        // an invisible square keeps every icon on the same 24 x 24 frame, whatever its strokes cover
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24))));
        foreach (var stroke in IconShapes.All[name])
        {
            var figure = new PathFigure { StartPoint = new Point(stroke[0].X, stroke[0].Y), IsClosed = false, IsFilled = false };
            foreach (var p in stroke.Skip(1))
                figure.Segments.Add(new LineSegment(new Point(p.X, p.Y), isStroked: true));
            var geometry = new PathGeometry(new[] { figure });
            geometry.Freeze();
            group.Children.Add(new GeometryDrawing(null, pen, geometry));
        }
        group.Freeze();

        var image = new DrawingImage(group);
        image.Freeze();
        lock (Cache) Cache[key] = image;
        return image;
    }

    /// <summary>The colour of an icon in its disabled state.</summary>
    public static string DisabledColor() => Theme.Blend(Theme.Colors["SURFACE"], Theme.Colors["ON_SURFACE"], .38);
}
