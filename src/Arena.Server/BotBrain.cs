using Arena.Sim;

namespace Arena.Server;

/// <summary>
/// A server-side bot. It produces the same <see cref="InputCmd"/> a human would, so the simulation
/// treats it like anyone else. It sees other ships as they were ~200 ms ago (reaction time),
/// aims with noise, and strafes, so it is beatable but not a punching bag.
/// </summary>
public sealed class BotBrain(int slot, string name, ulong seed)
{
    public static readonly string[] Names =
    [
        "Bot Vega", "Bot Orion", "Bot Lyra", "Bot Draco", "Bot Nova", "Bot Rigel", "Bot Talos", "Bot Ceres",
        "Bot Atlas", "Bot Mira", "Bot Pax", "Bot Juno",
    ];

    private const int ReactionTicks = 6;      // sees the world 200 ms late
    private const double AimNoise = 0.11;     // radians, ~6°
    private const double PreferredRange = 320;

    private Rng _rng = new(seed);
    private uint _seq;
    private int _target = -1;
    private int _retargetIn;
    private int _strafeSign = 1;
    private int _strafeIn;
    private double _wanderX = 800;
    private double _wanderY = 500;
    private int _wanderIn;
    private double _aimErr;

    public int Slot { get; } = slot;
    public string Name { get; } = name;

    public InputCmd Think(World w)
    {
        var me = w.Players[Slot];
        _seq++;
        if (!me.Active || !me.Alive || w.Phase != RoundPhase.Playing)
        {
            _target = -1;
            return new InputCmd(_seq, 0, 0, me.AimX, me.AimY, Buttons.None);
        }

        double mx = me.Motion.X;
        double my = me.Motion.Y;

        if (--_retargetIn <= 0)
        {
            _target = PickTarget(w, mx, my);
            _retargetIn = 10 + _rng.Next(10);
            _aimErr = (_rng.NextDouble() * 2 - 1) * AimNoise;
        }

        if (--_strafeIn <= 0)
        {
            _strafeSign = _rng.Next(2) == 0 ? -1 : 1;
            _strafeIn = 20 + _rng.Next(40);
        }

        double dirX;
        double dirY;
        bool fire = false;
        short aimX = me.AimX;
        short aimY = me.AimY;

        var seen = _target >= 0 ? w.PositionAt(_target, ReactionTicks) : null;
        if (seen is { } t && w.Players[_target].Alive)
        {
            double dx = t.X - mx;
            double dy = t.Y - my;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            double ux = dx / dist;
            double uy = dy / dist;

            // Close in or back off toward the preferred range, and strafe sideways.
            double radial = dist > PreferredRange + 60 ? 1 : dist < PreferredRange - 80 ? -1 : 0;
            dirX = ux * radial + -uy * _strafeSign * 0.9;
            dirY = uy * radial + ux * _strafeSign * 0.9;

            double angle = Math.Atan2(dy, dx) + _aimErr;
            aimX = (short)Math.Round(Math.Cos(angle) * 30000);
            aimY = (short)Math.Round(Math.Sin(angle) * 30000);
            bool clear = Geometry.RayWalls(w.Map, mx, my, ux, uy, dist) >= dist;
            fire = clear && dist < 700 && _rng.Next(4) != 0;
            if (!clear) _retargetIn = Math.Min(_retargetIn, 3);
        }
        else
        {
            if (--_wanderIn <= 0 || Near(mx, my, _wanderX, _wanderY, 40))
            {
                PickWanderPoint(w);
            }

            double dx = _wanderX - mx;
            double dy = _wanderY - my;
            double d = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
            dirX = dx / d;
            dirY = dy / d;
        }

        AvoidWalls(w.Map, mx, my, ref dirX, ref dirY);
        double len = Math.Sqrt(dirX * dirX + dirY * dirY);
        sbyte sx = 0;
        sbyte sy = 0;
        if (len > 0.01)
        {
            sx = (sbyte)Math.Round(dirX / len * 127);
            sy = (sbyte)Math.Round(dirY / len * 127);
        }

        // Same lag compensation a human gets: the server checks the shot against what the bot saw.
        uint view = w.Tick > ReactionTicks ? w.Tick - ReactionTicks : 0;
        return new InputCmd(_seq, sx, sy, aimX, aimY, fire ? Buttons.Fire : Buttons.None, view);
    }

    private int PickTarget(World w, double mx, double my)
    {
        int best = -1;
        double bestD = double.MaxValue;
        for (int j = 0; j < w.MaxPlayers; j++)
        {
            var o = w.Players[j];
            if (j == Slot || !o.Active || !o.Alive) continue;
            double dx = o.Motion.X - mx;
            double dy = o.Motion.Y - my;
            double d = Math.Sqrt(dx * dx + dy * dy);
            if (d > 900 || d < 1) continue;
            bool visible = Geometry.RayWalls(w.Map, mx, my, dx / d, dy / d, d) >= d;
            double score = visible ? d : d + 600; // prefer someone it can see
            if (score < bestD)
            {
                bestD = score;
                best = j;
            }
        }

        return best;
    }

    private void PickWanderPoint(World w)
    {
        // Head for a pickup that is up, otherwise a random spawn point.
        var spots = w.Map.Pickups.Select((p, k) => (p, k)).Where(x => w.PickupRespawn[x.k] == 0).ToArray();
        if (spots.Length > 0 && _rng.Next(2) == 0)
        {
            var s = spots[_rng.Next(spots.Length)].p;
            (_wanderX, _wanderY) = (s.X, s.Y);
        }
        else
        {
            (_wanderX, _wanderY) = w.Map.Spawns[_rng.Next(w.Map.Spawns.Length)];
        }

        _wanderIn = 90 + _rng.Next(90);
    }

    /// <summary>Feelers: if a wall is close ahead, turn toward whichever side is more open.</summary>
    private void AvoidWalls(ArenaMap map, double x, double y, ref double dx, ref double dy)
    {
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 0.01) return;
        double ux = dx / len;
        double uy = dy / len;
        const double look = 60;
        if (Geometry.RayWalls(map, x, y, ux, uy, look) >= look) return;

        double leftX = uy, leftY = -ux;
        double rightX = -uy, rightY = ux;
        double left = Geometry.RayWalls(map, x, y, leftX, leftY, 200);
        double right = Geometry.RayWalls(map, x, y, rightX, rightY, 200);
        (dx, dy) = left > right ? (leftX, leftY) : (rightX, rightY);
        _wanderIn = Math.Min(_wanderIn, 30);
    }

    private static bool Near(double ax, double ay, double bx, double by, double r) =>
        (ax - bx) * (ax - bx) + (ay - by) * (ay - by) < r * r;
}
