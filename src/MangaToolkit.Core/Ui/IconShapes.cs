namespace MangaToolkit.Ui;

/// <summary>
/// The stroke icons on a 24-unit grid: each icon is a list of polylines (was the ICONS table of ui/icons.py).
/// Drawing them is up to the app (src/MangaToolkit/Ui/Icons.cs); this is just the geometry.
/// </summary>
public static class IconShapes
{
    public sealed record Point(double X, double Y);

    private static Point P(double x, double y) => new(x, y);

    /// <summary>Points along a circular arc from angle a0 to a1 (degrees), n segments.</summary>
    public static Point[] Arc(double cx, double cy, double r, double a0, double a1, int n = 24)
    {
        var points = new Point[n + 1];
        for (var i = 0; i <= n; i++)
        {
            var angle = (a0 + (a1 - a0) * i / n) * Math.PI / 180.0;
            points[i] = P(cx + r * Math.Cos(angle), cy + r * Math.Sin(angle));
        }
        return points;
    }

    private static Point[] Line(params (double X, double Y)[] pts) => pts.Select(p => P(p.X, p.Y)).ToArray();

    /// <summary>A closed outline with eight teeth.</summary>
    private static Point[] Gear()
    {
        var points = new List<Point>();
        for (var tooth = 0; tooth < 8; tooth++)
            foreach (var (angle, r) in new[] { (-16.0, 7.0), (-9.0, 9.5), (9.0, 9.5), (16.0, 7.0) })
            {
                var a = (tooth * 45 + angle) * Math.PI / 180.0;
                points.Add(P(12 + r * Math.Cos(a), 12 + r * Math.Sin(a)));
            }
        points.Add(points[0]);
        return points.ToArray();
    }

    public static readonly IReadOnlyDictionary<string, IReadOnlyList<Point[]>> All = new Dictionary<string, IReadOnlyList<Point[]>>
    {
        ["folder"] = new[] { Line((3.0, 7.0), (9.5, 7.0), (11.5, 9.5), (21.0, 9.5), (21.0, 19.0), (3.0, 19.0), (3.0, 7.0)) },
        ["files"] = new[] { Line((6.0, 3.0), (14.0, 3.0), (19.0, 8.0), (19.0, 21.0), (6.0, 21.0), (6.0, 3.0)), Line((14.0, 3.0), (14.0, 8.0), (19.0, 8.0)) },
        ["check"] = new[] { Line((5.0, 12.5), (10.0, 17.5), (19.0, 7.0)) },
        ["close"] = new[] { Line((6.0, 6.0), (18.0, 18.0)), Line((18.0, 6.0), (6.0, 18.0)) },
        ["arrow_r"] = new[] { Line((5.0, 12.0), (19.0, 12.0)), Line((13.0, 6.0), (19.0, 12.0), (13.0, 18.0)) },
        ["trash"] = new[] { Line((4.0, 7.0), (20.0, 7.0)), Line((9.0, 7.0), (9.0, 4.0), (15.0, 4.0), (15.0, 7.0)), Line((6.0, 7.0), (7.0, 20.0), (17.0, 20.0), (18.0, 7.0)), Line((10.0, 11.0), (10.0, 16.0)), Line((14.0, 11.0), (14.0, 16.0)) },
        ["edit"] = new[] { Line((4.0, 20.0), (5.2, 15.0), (16.0, 3.8), (20.2, 8.0), (9.0, 19.2), (4.0, 20.0)), Line((14.0, 6.0), (18.0, 10.0)) },
        ["menu"] = new[] { Line((4.0, 6.0), (20.0, 6.0)), Line((4.0, 12.0), (20.0, 12.0)), Line((4.0, 18.0), (20.0, 18.0)) },
        ["chev_l"] = new[] { Line((15.0, 5.0), (8.0, 12.0), (15.0, 19.0)) },
        ["chev_r"] = new[] { Line((9.0, 5.0), (16.0, 12.0), (9.0, 19.0)) },
        ["plus"] = new[] { Line((12.0, 5.0), (12.0, 19.0)), Line((5.0, 12.0), (19.0, 12.0)) },
        ["minus"] = new[] { Line((5.0, 12.0), (19.0, 12.0)) },
        ["flag"] = new[] { Line((6.0, 3.0), (6.0, 21.0)), Line((6.0, 4.0), (18.0, 4.0), (15.0, 8.5), (18.0, 13.0), (6.0, 13.0)) },
        ["undo"] = new[] { Line((8, 5), (4, 9), (8, 13)),
                 Line((4, 9), (14, 9)).Concat(Arc(14, 13.5, 4.5, -90, 90).Skip(1)).Append(P(8, 18)).ToArray() },
        ["refresh"] = new[] { Arc(12, 12, 7.5, -30, 255, 32), Line((19, 4), (19, 8.5), (14.5, 8.5)) },
        ["help"] = new[] { Arc(12, 12, 9, 0, 360, 48), Arc(12, 9.7, 2.9, 180, 400).Concat(Line((12, 13.3), (12, 14.6))).ToArray(), Line((12, 17.6), (12, 17.7)) },
        ["circle"] = new[] { Arc(12, 12, 8, 0, 360, 48) },
        ["check_circle"] = new[] { Arc(12, 12, 9, 0, 360, 48), Line((8, 12.5), (11, 15.5), (16, 9)) },
        ["alert"] = new[] { Line((12.0, 4.0), (21.0, 20.0), (3.0, 20.0), (12.0, 4.0)), Line((12.0, 10.0), (12.0, 14.0)), Line((12.0, 17.0), (12.0, 17.2)) },
        ["image"] = new[] { Line((4.0, 5.0), (20.0, 5.0), (20.0, 19.0), (4.0, 19.0), (4.0, 5.0)), Line((4.0, 16.0), (9.0, 11.0), (13.0, 15.0), (15.0, 13.0), (20.0, 18.0)) },
        ["gear"] = new[] { Gear(), Arc(12, 12, 3, 0, 360, 24) },
        ["chev_d"] = new[] { Line((6.0, 9.0), (12.0, 15.0), (18.0, 9.0)) },
    };
}
