namespace Arena.Sim;

/// <summary>The part of a ship's state that the client predicts.</summary>
public struct MotionState
{
    public double X;
    public double Y;
    public double VX;
    public double VY;
    public int BoostTicks;

    public MotionState(double x, double y)
    {
        X = x;
        Y = y;
    }

    public override readonly string ToString() => $"({X}, {Y}) v=({VX}, {VY}) boost={BoostTicks}";
}

/// <summary>
/// Ship movement for one tick. This exact function is ported to web/src/sim/motion.ts and
/// checked against golden vectors: only + - * / sqrt and floor, applied in the same order,
/// so both runtimes produce identical IEEE-754 doubles. Do not reorder operations, add
/// trigonometry or use Math.Round (banker's rounding in .NET, half-up in JavaScript).
/// </summary>
public static class Motion
{
    public static void Step(ref MotionState m, in InputCmd input, ArenaMap map)
    {
        double ix = input.MoveX;
        double iy = input.MoveY;
        double len2 = ix * ix + iy * iy;
        if (len2 > SimConstants.StickMax * SimConstants.StickMax)
        {
            double s = SimConstants.StickMax / Math.Sqrt(len2);
            ix = ix * s;
            iy = iy * s;
        }

        double vx = (m.VX + ix * SimConstants.AccelPerTick / SimConstants.StickMax) * SimConstants.Friction;
        double vy = (m.VY + iy * SimConstants.AccelPerTick / SimConstants.StickMax) * SimConstants.Friction;

        double max = m.BoostTicks > 0 ? SimConstants.MaxSpeedBoost : SimConstants.MaxSpeed;
        double sp2 = vx * vx + vy * vy;
        if (sp2 > max * max)
        {
            double s = max / Math.Sqrt(sp2);
            vx = vx * s;
            vy = vy * s;
        }
        else if (len2 == 0 && sp2 < SimConstants.StopSpeed * SimConstants.StopSpeed)
        {
            vx = 0;
            vy = 0;
        }

        double x = m.X + vx * SimConstants.Dt;
        double y = m.Y + vy * SimConstants.Dt;

        var walls = map.Walls;
        for (int i = 0; i < walls.Length; i++)
        {
            ResolveWall(ref x, ref y, ref vx, ref vy, walls[i]);
        }

        m.X = Quantize(x);
        m.Y = Quantize(y);
        m.VX = Quantize(vx);
        m.VY = Quantize(vy);
        if (m.BoostTicks > 0)
        {
            m.BoostTicks--;
        }
    }

    /// <summary>Snap to the 1/16 grid. floor(v*16 + 0.5) is exact and identical in .NET and JS.</summary>
    public static double Quantize(double v) => Math.Floor(v * SimConstants.Quantum + 0.5) / SimConstants.Quantum;

    private static void ResolveWall(ref double x, ref double y, ref double vx, ref double vy, in Wall w)
    {
        const double r = SimConstants.ShipRadius;
        double cx = x < w.MinX ? w.MinX : (x > w.MaxX ? w.MaxX : x);
        double cy = y < w.MinY ? w.MinY : (y > w.MaxY ? w.MaxY : y);
        double dx = x - cx;
        double dy = y - cy;
        double d2 = dx * dx + dy * dy;
        if (d2 >= r * r)
        {
            return;
        }

        double nx;
        double ny;
        if (d2 > 0)
        {
            double d = Math.Sqrt(d2);
            nx = dx / d;
            ny = dy / d;
            double push = r - d;
            x = x + nx * push;
            y = y + ny * push;
        }
        else
        {
            // Centre inside the box (cannot happen at our speeds, but stay safe): leave by the shortest side.
            double left = x - w.MinX;
            double right = w.MaxX - x;
            double top = y - w.MinY;
            double bottom = w.MaxY - y;
            double min = Math.Min(Math.Min(left, right), Math.Min(top, bottom));
            if (min == left) { nx = -1; ny = 0; x = w.MinX - r; }
            else if (min == right) { nx = 1; ny = 0; x = w.MaxX + r; }
            else if (min == top) { nx = 0; ny = -1; y = w.MinY - r; }
            else { nx = 0; ny = 1; y = w.MaxY + r; }
        }

        double vn = vx * nx + vy * ny;
        if (vn < 0)
        {
            vx = vx - vn * nx;
            vy = vy - vn * ny;
        }
    }
}
