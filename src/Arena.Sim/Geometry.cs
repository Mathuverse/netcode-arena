namespace Arena.Sim;

public static class Geometry
{
    /// <summary>Distance along a unit ray to the first point of a circle, or +inf.</summary>
    public static double RayCircle(double ox, double oy, double dx, double dy, double cx, double cy, double r)
    {
        double fx = ox - cx;
        double fy = oy - cy;
        double b = fx * dx + fy * dy;
        double c = fx * fx + fy * fy - r * r;
        if (c <= 0)
        {
            return 0; // origin already inside
        }

        if (b > 0)
        {
            return double.PositiveInfinity; // pointing away
        }

        double disc = b * b - c;
        if (disc < 0)
        {
            return double.PositiveInfinity;
        }

        return -b - Math.Sqrt(disc);
    }

    /// <summary>Distance along a unit ray to an axis-aligned box (slab method), or +inf.</summary>
    public static double RayBox(double ox, double oy, double dx, double dy, in Wall w)
    {
        double tmin = 0;
        double tmax = double.PositiveInfinity;
        if (!Slab(ox, dx, w.MinX, w.MaxX, ref tmin, ref tmax) || !Slab(oy, dy, w.MinY, w.MaxY, ref tmin, ref tmax))
        {
            return double.PositiveInfinity;
        }

        return tmin;
    }

    private static bool Slab(double o, double d, double min, double max, ref double tmin, ref double tmax)
    {
        if (d == 0)
        {
            return o >= min && o <= max;
        }

        double t1 = (min - o) / d;
        double t2 = (max - o) / d;
        if (t1 > t2)
        {
            (t1, t2) = (t2, t1);
        }

        tmin = Math.Max(tmin, t1);
        tmax = Math.Min(tmax, t2);
        return tmin <= tmax;
    }

    /// <summary>Nearest wall hit along a unit ray, capped at maxDist.</summary>
    public static double RayWalls(ArenaMap map, double ox, double oy, double dx, double dy, double maxDist)
    {
        double best = maxDist;
        foreach (var w in map.Walls)
        {
            double t = RayBox(ox, oy, dx, dy, w);
            if (t < best)
            {
                best = t;
            }
        }

        return best;
    }
}
