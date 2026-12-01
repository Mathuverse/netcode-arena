namespace Arena.Sim;

public enum RoundPhase : byte { Playing = 0, Intermission = 1 }

public sealed class Player
{
    public bool Active;
    public MotionState Motion;
    public short AimX = 1;
    public short AimY;
    public int Hp;
    public int Shield;
    public bool Alive;
    public int RespawnTicks;
    public int Cooldown;
    public int Protection;
    public int Kills;
    public int Deaths;
    /// <summary>Sequence number of the last input the server applied (the client's ack).</summary>
    public uint LastSeq;
    public InputCmd LastInput;
    /// <summary>Lag compensation for this shooter (the debug overlay can switch it off).</summary>
    public bool LagCompensation = true;

    public Player Clone() => (Player)MemberwiseClone();
}

public readonly record struct ShotEvent(int Shooter, double X0, double Y0, double X1, double Y1, int Target, double RewindTicks);

public readonly record struct KillEvent(int Killer, int Victim);

public readonly record struct PickupEvent(int Player, int Pickup, PickupKind Kind);

/// <summary>
/// The authoritative game state of one room, advanced at a fixed 30 Hz by <see cref="Step"/>.
/// Pure: no clock, no I/O, no threads. Same seed + same inputs = same state, which the tests check.
/// </summary>
public sealed class World
{
    public ArenaMap Map { get; }
    public int MaxPlayers { get; }
    public Player[] Players { get; private set; }
    public uint Tick { get; private set; }
    public RoundPhase Phase { get; private set; }
    public int PhaseTicksLeft { get; private set; }
    public int Round { get; private set; }
    /// <summary>Ticks until each pickup is available again (0 = on the map).</summary>
    public int[] PickupRespawn { get; private set; }

    // Events produced by the last Step (cleared at the start of each Step).
    public List<ShotEvent> Shots { get; private set; } = [];
    public List<KillEvent> Kills { get; private set; } = [];
    public List<PickupEvent> PickupsTaken { get; private set; } = [];

    private Rng _rng;
    // Lag-compensation history: positions at the end of the last HistoryTicks ticks.
    private double[] _histX;
    private double[] _histY;
    private bool[] _histAlive;
    private uint[] _histTick;
    private InputCmd[] _applied;

    public World(ArenaMap map, int maxPlayers, ulong seed)
    {
        Map = map;
        MaxPlayers = maxPlayers;
        Players = new Player[maxPlayers];
        for (int i = 0; i < maxPlayers; i++)
        {
            Players[i] = new Player();
        }

        PickupRespawn = new int[map.Pickups.Length];
        _rng = new Rng(seed);
        _histX = new double[SimConstants.HistoryTicks * maxPlayers];
        _histY = new double[SimConstants.HistoryTicks * maxPlayers];
        _histAlive = new bool[SimConstants.HistoryTicks * maxPlayers];
        _histTick = new uint[SimConstants.HistoryTicks];
        Array.Fill(_histTick, uint.MaxValue);
        _applied = new InputCmd[maxPlayers];
        Phase = RoundPhase.Playing;
        PhaseTicksLeft = SimConstants.RoundTicks;
        Round = 1;
    }

    public int ActiveCount => Players.Count(p => p.Active);

    /// <summary>Takes the first free slot. Returns -1 when the room is full.</summary>
    public int AddPlayer()
    {
        for (int i = 0; i < MaxPlayers; i++)
        {
            if (!Players[i].Active)
            {
                Players[i] = new Player { Active = true };
                for (int h = 0; h < SimConstants.HistoryTicks; h++)
                {
                    _histAlive[h * MaxPlayers + i] = false;
                }

                Respawn(i);
                return i;
            }
        }

        return -1;
    }

    public void RemovePlayer(int slot) => Players[slot] = new Player();

    /// <summary>
    /// Advances one tick. <paramref name="inputs"/> holds at most one command per slot; a null entry
    /// (late or lost input) repeats the player's previous movement without firing.
    /// </summary>
    public void Step(ReadOnlySpan<InputCmd?> inputs)
    {
        Shots.Clear();
        Kills.Clear();
        PickupsTaken.Clear();
        Tick++;

        if (Phase == RoundPhase.Intermission)
        {
            // Nobody moves, but inputs are still consumed and acknowledged so clients stay in step.
            for (int i = 0; i < MaxPlayers && i < inputs.Length; i++)
            {
                if (Players[i].Active && inputs[i] is { } held)
                {
                    Players[i].LastSeq = held.Seq;
                    Players[i].LastInput = held;
                }
            }

            if (--PhaseTicksLeft <= 0)
            {
                StartRound();
            }

            RecordHistory();
            return;
        }

        for (int i = 0; i < MaxPlayers; i++)
        {
            var p = Players[i];
            if (!p.Active)
            {
                continue;
            }

            InputCmd cmd;
            if (i < inputs.Length && inputs[i] is { } fresh)
            {
                cmd = fresh;
                p.LastSeq = fresh.Seq;
                p.LastInput = fresh;
            }
            else
            {
                cmd = p.LastInput.AsRepeat();
            }

            _applied[i] = cmd;

            if (!p.Alive)
            {
                if (--p.RespawnTicks <= 0)
                {
                    Respawn(i);
                }

                continue;
            }

            Motion.Step(ref p.Motion, cmd, Map);
            if (cmd.AimX != 0 || cmd.AimY != 0)
            {
                p.AimX = cmd.AimX;
                p.AimY = cmd.AimY;
            }

            if (p.Cooldown > 0) p.Cooldown--;
            if (p.Protection > 0) p.Protection--;
        }

        RecordHistory();

        for (int i = 0; i < MaxPlayers; i++)
        {
            var p = Players[i];
            if (p.Active && p.Alive && _applied[i].Fire && p.Cooldown == 0)
            {
                Fire(i, _applied[i]);
            }
        }

        UpdatePickups();

        if (--PhaseTicksLeft <= 0)
        {
            Phase = RoundPhase.Intermission;
            PhaseTicksLeft = SimConstants.IntermissionTicks;
        }
    }

    /// <summary>Position of a player <paramref name="ticksBack"/> ticks ago (fractional), or null if not hittable then.</summary>
    public (double X, double Y)? PositionAt(int slot, double ticksBack)
    {
        int k = (int)Math.Floor(ticksBack);
        double f = ticksBack - k;
        if (k < 0 || k + 1 >= SimConstants.HistoryTicks || Tick < (uint)(k + 1))
        {
            return null;
        }

        int a = HistIndex(Tick - (uint)k);
        int b = HistIndex(Tick - (uint)k - 1);
        if (a < 0 || !_histAlive[a * MaxPlayers + slot])
        {
            return null;
        }

        double ax = _histX[a * MaxPlayers + slot];
        double ay = _histY[a * MaxPlayers + slot];
        if (f == 0 || b < 0 || !_histAlive[b * MaxPlayers + slot])
        {
            return (ax, ay);
        }

        double bx = _histX[b * MaxPlayers + slot];
        double by = _histY[b * MaxPlayers + slot];
        return (ax + (bx - ax) * f, ay + (by - ay) * f);
    }

    private int HistIndex(uint tick)
    {
        int h = (int)(tick % SimConstants.HistoryTicks);
        return _histTick[h] == tick ? h : -1;
    }

    private void RecordHistory()
    {
        int h = (int)(Tick % SimConstants.HistoryTicks);
        _histTick[h] = Tick;
        for (int i = 0; i < MaxPlayers; i++)
        {
            var p = Players[i];
            _histX[h * MaxPlayers + i] = p.Motion.X;
            _histY[h * MaxPlayers + i] = p.Motion.Y;
            _histAlive[h * MaxPlayers + i] = p.Active && p.Alive;
        }
    }

    private void Fire(int shooter, in InputCmd cmd)
    {
        var p = Players[shooter];
        p.Cooldown = SimConstants.FireCooldownTicks;

        double len = Math.Sqrt((double)p.AimX * p.AimX + (double)p.AimY * p.AimY);
        double dx = p.AimX / len;
        double dy = p.AimY / len;
        double ox = p.Motion.X;
        double oy = p.Motion.Y;
        double wallDist = Geometry.RayWalls(Map, ox, oy, dx, dy, SimConstants.ShotRange);

        double rewind = 0;
        if (p.LagCompensation && cmd.ViewTick != 0)
        {
            double viewTime = cmd.ViewTick + cmd.ViewFrac / 256.0;
            rewind = Math.Clamp(Tick - viewTime, 0, SimConstants.MaxRewindTicks);
        }

        int target = -1;
        double best = wallDist;
        for (int j = 0; j < MaxPlayers; j++)
        {
            var t = Players[j];
            if (j == shooter || !t.Active || !t.Alive)
            {
                continue;
            }

            var pos = rewind == 0 ? (t.Motion.X, t.Motion.Y) : PositionAt(j, rewind);
            if (pos is not { } at)
            {
                continue;
            }

            double d = Geometry.RayCircle(ox, oy, dx, dy, at.X, at.Y, SimConstants.ShipRadius);
            if (d < best)
            {
                best = d;
                target = j;
            }
        }

        Shots.Add(new ShotEvent(shooter, ox, oy, ox + dx * best, oy + dy * best, target, rewind));
        if (target >= 0)
        {
            Damage(target, shooter);
        }
    }

    private void Damage(int victim, int attacker)
    {
        var v = Players[victim];
        if (v.Protection > 0)
        {
            return;
        }

        int dmg = SimConstants.ShotDamage;
        int absorbed = Math.Min(v.Shield, dmg);
        v.Shield -= absorbed;
        v.Hp -= dmg - absorbed;
        if (v.Hp > 0)
        {
            return;
        }

        v.Alive = false;
        v.Hp = 0;
        v.Shield = 0;
        v.RespawnTicks = SimConstants.RespawnTicks;
        v.Motion.VX = 0;
        v.Motion.VY = 0;
        v.Motion.BoostTicks = 0;
        v.Deaths++;
        Players[attacker].Kills++;
        Kills.Add(new KillEvent(attacker, victim));
    }

    private void UpdatePickups()
    {
        const double reach = SimConstants.ShipRadius + SimConstants.PickupRadius;
        for (int k = 0; k < PickupRespawn.Length; k++)
        {
            if (PickupRespawn[k] > 0)
            {
                PickupRespawn[k]--;
                continue;
            }

            var spot = Map.Pickups[k];
            for (int i = 0; i < MaxPlayers; i++)
            {
                var p = Players[i];
                if (!p.Active || !p.Alive)
                {
                    continue;
                }

                double dx = p.Motion.X - spot.X;
                double dy = p.Motion.Y - spot.Y;
                if (dx * dx + dy * dy >= reach * reach)
                {
                    continue;
                }

                if (spot.Kind == PickupKind.Shield)
                {
                    p.Shield = SimConstants.ShieldAmount;
                }
                else
                {
                    p.Motion.BoostTicks = SimConstants.BoostTicks;
                }

                PickupRespawn[k] = SimConstants.PickupRespawnTicks;
                PickupsTaken.Add(new PickupEvent(i, k, spot.Kind));
                break;
            }
        }
    }

    /// <summary>Spawns at a point far from living opponents, picked at random among the safest few.</summary>
    private void Respawn(int slot)
    {
        var spawns = Map.Spawns;
        Span<double> safety = stackalloc double[spawns.Length];
        double bestSafety = 0;
        for (int s = 0; s < spawns.Length; s++)
        {
            double min = double.MaxValue;
            for (int j = 0; j < MaxPlayers; j++)
            {
                var o = Players[j];
                if (j == slot || !o.Active || !o.Alive)
                {
                    continue;
                }

                double dx = o.Motion.X - spawns[s].X;
                double dy = o.Motion.Y - spawns[s].Y;
                min = Math.Min(min, dx * dx + dy * dy);
            }

            safety[s] = min;
            bestSafety = Math.Max(bestSafety, min);
        }

        // Candidates: spawns at least half as safe (by squared distance) as the safest one.
        int count = 0;
        for (int s = 0; s < spawns.Length; s++)
        {
            if (safety[s] >= bestSafety * 0.5) count++;
        }

        int pick = _rng.Next(count);
        int chosen = 0;
        for (int s = 0; s < spawns.Length; s++)
        {
            if (safety[s] >= bestSafety * 0.5 && pick-- == 0)
            {
                chosen = s;
                break;
            }
        }

        var p = Players[slot];
        p.Motion = new MotionState(spawns[chosen].X, spawns[chosen].Y);
        p.Alive = true;
        p.Hp = SimConstants.MaxHp;
        p.Shield = 0;
        p.Cooldown = 0;
        p.Protection = SimConstants.SpawnProtectionTicks;
        p.RespawnTicks = 0;
        // Face the arena centre (integers only, no trig).
        p.AimX = (short)Math.Sign(Map.Width / 2 - spawns[chosen].X);
        p.AimY = (short)Math.Sign(Map.Height / 2 - spawns[chosen].Y);
        if (p.AimX == 0 && p.AimY == 0) p.AimX = 1;
    }

    private void StartRound()
    {
        Round++;
        Phase = RoundPhase.Playing;
        PhaseTicksLeft = SimConstants.RoundTicks;
        Array.Clear(PickupRespawn);
        for (int i = 0; i < MaxPlayers; i++)
        {
            var p = Players[i];
            if (!p.Active) continue;
            p.Kills = 0;
            p.Deaths = 0;
            p.Motion.BoostTicks = 0;
            Respawn(i);
        }
    }

    public World Clone()
    {
        var w = (World)MemberwiseClone();
        w.Players = Players.Select(p => p.Clone()).ToArray();
        w.PickupRespawn = (int[])PickupRespawn.Clone();
        w._histX = (double[])_histX.Clone();
        w._histY = (double[])_histY.Clone();
        w._histAlive = (bool[])_histAlive.Clone();
        w._histTick = (uint[])_histTick.Clone();
        w._applied = (InputCmd[])_applied.Clone();
        w.Shots = [.. Shots];
        w.Kills = [.. Kills];
        w.PickupsTaken = [.. PickupsTaken];
        return w;
    }

    /// <summary>FNV-1a over every field that affects the future, for determinism tests.</summary>
    public ulong StateHash()
    {
        var h = new Fnv();
        h.Add(Tick);
        h.Add((int)Phase);
        h.Add(PhaseTicksLeft);
        h.Add(Round);
        h.Add(_rng.State);
        foreach (var r in PickupRespawn) h.Add(r);
        foreach (var p in Players)
        {
            h.Add(p.Active ? 1 : 0);
            h.Add(p.Motion.X); h.Add(p.Motion.Y); h.Add(p.Motion.VX); h.Add(p.Motion.VY); h.Add(p.Motion.BoostTicks);
            h.Add(p.AimX); h.Add(p.AimY); h.Add(p.Hp); h.Add(p.Shield); h.Add(p.Alive ? 1 : 0);
            h.Add(p.RespawnTicks); h.Add(p.Cooldown); h.Add(p.Protection); h.Add(p.Kills); h.Add(p.Deaths); h.Add(p.LastSeq);
        }

        return h.Value;
    }

    private struct Fnv
    {
        public ulong Value = 14695981039346656037UL;

        public Fnv() { }

        public void Add(ulong v)
        {
            for (int i = 0; i < 8; i++)
            {
                Value ^= (v >> (i * 8)) & 0xFF;
                Value *= 1099511628211UL;
            }
        }

        public void Add(long v) => Add((ulong)v);
        public void Add(int v) => Add((ulong)(long)v);
        public void Add(uint v) => Add((ulong)v);
        public void Add(double v) => Add((ulong)BitConverter.DoubleToInt64Bits(v));
    }
}
