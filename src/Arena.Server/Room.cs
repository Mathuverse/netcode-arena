using Arena.Protocol;
using Arena.Sim;

namespace Arena.Server;

/// <summary>One match: a <see cref="World"/> plus the sessions in its slots. Touched only by the tick thread.</summary>
public sealed class Room
{
    private const int ScoresEveryTicks = 15;

    private readonly ClientSession?[] _sessions;
    private readonly InputCmd?[] _inputs;
    private readonly byte[] _scratch = new byte[4096];
    private readonly double _interestRadius;
    private bool _rosterDirty;
    private bool _scoresDirty;

    public Room(string code, bool isPrivate, int maxPlayers, double interestRadius, ulong seed)
    {
        Code = code;
        IsPrivate = isPrivate;
        World = new World(ArenaMap.Default, maxPlayers, seed);
        _sessions = new ClientSession?[maxPlayers];
        _inputs = new InputCmd?[maxPlayers];
        _interestRadius = interestRadius;
    }

    public string Code { get; }
    public bool IsPrivate { get; }
    public World World { get; }
    public int Humans { get; private set; }
    public int FreeSlots => World.MaxPlayers - World.ActiveCount;

    /// <summary>Bytes handed to the network for this room since start (all its clients).</summary>
    public long BytesSent { get; private set; }

    public IEnumerable<ClientSession> Sessions => _sessions.OfType<ClientSession>();

    public int Add(ClientSession session)
    {
        int slot = World.AddPlayer();
        if (slot < 0) return -1;
        _sessions[slot] = session;
        session.Room = this;
        session.Slot = slot;
        World.Players[slot].LagCompensation = session.LagCompensation;
        Humans++;
        _rosterDirty = true;
        _scoresDirty = true;
        return slot;
    }

    public void Remove(ClientSession session)
    {
        if (session.Room != this || session.Slot < 0) return;
        World.RemovePlayer(session.Slot);
        _sessions[session.Slot] = null;
        session.Room = null;
        session.Slot = -1;
        Humans--;
        _rosterDirty = true;
        _scoresDirty = true;
    }

    public void Tick(ushort lastTickMicros)
    {
        for (int i = 0; i < _sessions.Length; i++)
        {
            var s = _sessions[i];
            if (s is null)
            {
                _inputs[i] = null;
                continue;
            }

            World.Players[i].LagCompensation = s.LagCompensation;
            _inputs[i] = s.TakeInput();
        }

        World.Step(_inputs);
        if (World.Kills.Count > 0) _scoresDirty = true;

        if (_rosterDirty) Broadcast(BuildRoster());
        _rosterDirty = false;

        if (_scoresDirty || World.Tick % ScoresEveryTicks == 0) Broadcast(BuildScores());
        _scoresDirty = false;

        var all = new EntityState?[World.MaxPlayers];
        for (int i = 0; i < all.Length; i++)
        {
            var p = World.Players[i];
            if (p.Active) all[i] = ToEntity(p);
        }

        var shots = World.Shots.Select(s => new ShotWire(
            (byte)s.Shooter,
            SnapshotCodec.ToWire(s.X0), SnapshotCodec.ToWire(s.Y0), SnapshotCodec.ToWire(s.X1), SnapshotCodec.ToWire(s.Y1),
            s.Target < 0 ? SnapshotCodec.NoTarget : (byte)s.Target,
            (ushort)Math.Round(s.RewindTicks * 1000.0 / SimConstants.TickRate))).ToList();
        var kills = World.Kills.Select(k => new PairWire((byte)k.Killer, (byte)k.Victim)).ToList();
        var picks = World.PickupsTaken.Select(p => new PairWire((byte)p.Player, (byte)p.Pickup)).ToList();
        byte pickupMask = 0;
        for (int k = 0; k < World.PickupRespawn.Length; k++)
        {
            if (World.PickupRespawn[k] == 0) pickupMask |= (byte)(1 << k);
        }

        for (int i = 0; i < _sessions.Length; i++)
        {
            if (_sessions[i] is not { } s) continue;
            var me = World.Players[i];
            var visible = FilterInterest(s, i, all);
            var snap = new Snapshot
            {
                Tick = World.Tick,
                BaseTick = s.AckTick,
                AckSeq = me.LastSeq,
                ServerTickMicros = lastTickMicros,
                Phase = World.Phase,
                PhaseTicksLeft = (ushort)World.PhaseTicksLeft,
                Round = (ushort)World.Round,
                Own = ToOwn(me),
                PickupMask = pickupMask,
                Entities = visible,
                Shots = shots,
                Kills = kills,
                PickupsTaken = picks,
            };

            var baseEntities = s.SentAt(s.AckTick);
            int n = SnapshotCodec.Encode(_scratch, snap, baseEntities);
            s.RecordSent(World.Tick, visible);
            Send(s, _scratch.AsSpan(0, n));
        }
    }

    /// <summary>Area of interest with hysteresis: enter inside the radius, leave beyond radius + 10 %.</summary>
    private EntityState?[] FilterInterest(ClientSession s, int self, EntityState?[] all)
    {
        var me = World.Players[self].Motion;
        double enter = _interestRadius * _interestRadius;
        double leave = _interestRadius * 1.1 * (_interestRadius * 1.1);
        var visible = new EntityState?[all.Length];
        for (int j = 0; j < all.Length; j++)
        {
            if (all[j] is null)
            {
                s.SetInView(j, false);
                continue;
            }

            if (j == self)
            {
                visible[j] = all[j];
                continue;
            }

            var o = World.Players[j].Motion;
            double dx = o.X - me.X;
            double dy = o.Y - me.Y;
            double d2 = dx * dx + dy * dy;
            bool inView = s.InterestHas(j) ? d2 < leave : d2 < enter;
            s.SetInView(j, inView);
            if (inView) visible[j] = all[j];
        }

        return visible;
    }

    private static EntityState ToEntity(Player p)
    {
        var flags = EntityFlags.None;
        if (p.Alive) flags |= EntityFlags.Alive;
        if (p.Protection > 0) flags |= EntityFlags.Protected;
        if (p.Motion.BoostTicks > 0) flags |= EntityFlags.Boosted;
        if (p.Shield > 0) flags |= EntityFlags.Shielded;
        return new EntityState(
            SnapshotCodec.ToWire(p.Motion.X), SnapshotCodec.ToWire(p.Motion.Y),
            SnapshotCodec.AimToByte(p.AimX, p.AimY), (byte)p.Hp, (byte)p.Shield, flags);
    }

    private static OwnState ToOwn(Player p)
    {
        var e = ToEntity(p);
        return new OwnState(
            e.X, e.Y, SnapshotCodec.ToWire(p.Motion.VX), SnapshotCodec.ToWire(p.Motion.VY),
            (byte)Math.Min(p.Motion.BoostTicks, 255), e.Hp, e.Shield, e.Flags,
            (byte)Math.Min(p.RespawnTicks, 255), (byte)p.Cooldown);
    }

    private byte[] BuildRoster()
    {
        var entries = new List<RosterEntry>();
        for (int i = 0; i < _sessions.Length; i++)
        {
            if (_sessions[i] is { } s) entries.Add(new RosterEntry((byte)i, false, s.Name));
        }

        int n = ServerMessages.WriteRoster(_scratch, entries.ToArray());
        return _scratch[..n];
    }

    private byte[] BuildScores()
    {
        var entries = new List<ScoreEntry>();
        for (int i = 0; i < World.MaxPlayers; i++)
        {
            var p = World.Players[i];
            if (p.Active) entries.Add(new ScoreEntry((byte)i, (ushort)p.Kills, (ushort)p.Deaths));
        }

        int n = ServerMessages.WriteScores(_scratch, entries.ToArray());
        return _scratch[..n];
    }

    private void Broadcast(ReadOnlySpan<byte> message)
    {
        foreach (var s in _sessions)
        {
            if (s is not null) Send(s, message);
        }
    }

    public void Send(ClientSession s, ReadOnlySpan<byte> message)
    {
        // Payload plus the server-to-client WebSocket frame header (2 bytes under 126, else 4). TCP/IP not included.
        BytesSent += message.Length + (message.Length < 126 ? 2 : 4);
        s.Enqueue(message.ToArray());
    }
}
