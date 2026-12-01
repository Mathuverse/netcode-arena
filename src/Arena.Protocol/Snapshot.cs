using Arena.Sim;

namespace Arena.Protocol;

[Flags]
public enum EntityFlags : byte
{
    None = 0,
    Alive = 1,
    Protected = 2,
    Boosted = 4,
    Shielded = 8,
}

/// <summary>What other clients see of a ship. Positions are the sim's 1/16 grid as int16.</summary>
public record struct EntityState(short X, short Y, byte Aim, byte Hp, byte Shield, EntityFlags Flags);

/// <summary>Exact state of the receiving player's own ship, used for reconciliation.</summary>
public record struct OwnState(
    short X, short Y, short VX, short VY,
    byte BoostTicks, byte Hp, byte Shield, EntityFlags Flags, byte RespawnTicks, byte Cooldown);

/// <summary>A shot for drawing. RewindMs = how far back the server looked for this hit (lag compensation).</summary>
public readonly record struct ShotWire(byte Shooter, short X0, short Y0, short X1, short Y1, byte Target, ushort RewindMs = 0);

public readonly record struct PairWire(byte A, byte B);

/// <summary>
/// One server snapshot as the client sees it after decoding (entities already merged with the
/// delta base). <see cref="Entities"/> is indexed by slot; null = not in view.
/// </summary>
public sealed class Snapshot
{
    public uint Tick;
    public uint BaseTick;            // 0 = full snapshot
    public uint AckSeq;              // last input sequence the server applied for this client
    public ushort ServerTickMicros;  // cost of the tick that produced this snapshot (whole process)
    public RoundPhase Phase;
    public ushort PhaseTicksLeft;
    public ushort Round;
    public OwnState Own;
    public byte PickupMask;          // bit k = pickup k is on the map
    public EntityState?[] Entities = [];
    public List<ShotWire> Shots = [];
    public List<PairWire> Kills = [];         // (killer, victim)
    public List<PairWire> PickupsTaken = [];  // (player, pickup index)
}

/// <summary>
/// Snapshot wire format (little-endian):
/// <code>
/// u8 type | u32 tick | u32 baseTick | u32 ackSeq | u16 tickMicros | u8 phase | u16 phaseTicksLeft | u16 round
/// own: i16 x, i16 y, i16 vx, i16 vy, u8 boost, u8 hp, u8 shield, u8 flags, u8 respawn, u8 cooldown   (14 bytes)
/// u8 pickupMask
/// u8 maxSlots | u8 entityCount | entityCount × (u8 slot, u8 fieldMask, fields...)
///     fieldMask: 1 pos (i16 x, i16 y) | 2 aim (u8) | 4 hp (u8) | 8 shield (u8) | 16 flags (u8) | 128 removed
/// u8 shotCount × (u8 shooter, i16 x0, i16 y0, i16 x1, i16 y1, u8 target(255 = none), u8 rewind in 2 ms units)
/// u8 killCount × (u8 killer, u8 victim) | u8 pickupCount × (u8 player, u8 pickup)
/// </code>
/// An entity is written only if it changed since the base snapshot the client acknowledged.
/// </summary>
public static class SnapshotCodec
{
    public const byte NoTarget = 255;
    private const byte FPos = 1, FAim = 2, FHp = 4, FShield = 8, FFlags = 16, FRemoved = 128;

    public static int Encode(Span<byte> buf, Snapshot s, EntityState?[]? baseEntities)
    {
        var w = new WireWriter(buf);
        w.U8((byte)MsgType.Snapshot);
        w.U32(s.Tick);
        w.U32(baseEntities is null ? 0 : s.BaseTick);
        w.U32(s.AckSeq);
        w.U16(s.ServerTickMicros);
        w.U8((byte)s.Phase);
        w.U16(s.PhaseTicksLeft);
        w.U16(s.Round);

        var o = s.Own;
        w.I16(o.X); w.I16(o.Y); w.I16(o.VX); w.I16(o.VY);
        w.U8(o.BoostTicks); w.U8(o.Hp); w.U8(o.Shield); w.U8((byte)o.Flags); w.U8(o.RespawnTicks); w.U8(o.Cooldown);
        w.U8(s.PickupMask);

        w.U8((byte)s.Entities.Length);
        int countAt = w.Placeholder();
        byte count = 0;
        for (int i = 0; i < s.Entities.Length; i++)
        {
            var cur = s.Entities[i];
            var prev = baseEntities is not null && i < baseEntities.Length ? baseEntities[i] : null;
            if (cur is not { } c)
            {
                if (prev is not null)
                {
                    w.U8((byte)i);
                    w.U8(FRemoved);
                    count++;
                }

                continue;
            }

            byte mask = 0;
            if (prev is not { } p)
            {
                mask = FPos | FAim | FHp | FShield | FFlags;
            }
            else
            {
                if (c.X != p.X || c.Y != p.Y) mask |= FPos;
                if (c.Aim != p.Aim) mask |= FAim;
                if (c.Hp != p.Hp) mask |= FHp;
                if (c.Shield != p.Shield) mask |= FShield;
                if (c.Flags != p.Flags) mask |= FFlags;
                if (mask == 0) continue;
            }

            w.U8((byte)i);
            w.U8(mask);
            if ((mask & FPos) != 0) { w.I16(c.X); w.I16(c.Y); }
            if ((mask & FAim) != 0) w.U8(c.Aim);
            if ((mask & FHp) != 0) w.U8(c.Hp);
            if ((mask & FShield) != 0) w.U8(c.Shield);
            if ((mask & FFlags) != 0) w.U8((byte)c.Flags);
            count++;
        }

        w.Patch(countAt, count);

        w.U8((byte)s.Shots.Count);
        foreach (var sh in s.Shots)
        {
            w.U8(sh.Shooter); w.I16(sh.X0); w.I16(sh.Y0); w.I16(sh.X1); w.I16(sh.Y1); w.U8(sh.Target); w.U8((byte)Math.Min(255, sh.RewindMs / 2));
        }

        w.U8((byte)s.Kills.Count);
        foreach (var k in s.Kills) { w.U8(k.A); w.U8(k.B); }
        w.U8((byte)s.PickupsTaken.Count);
        foreach (var k in s.PickupsTaken) { w.U8(k.A); w.U8(k.B); }
        return w.Length;
    }

    /// <summary>
    /// Decodes a snapshot (after the type byte has been checked). <paramref name="baseLookup"/> returns
    /// the entities of an earlier snapshot by tick; a delta whose base is unknown throws.
    /// </summary>
    public static Snapshot Decode(ReadOnlySpan<byte> buf, Func<uint, EntityState?[]?> baseLookup)
    {
        var r = new WireReader(buf);
        if (r.U8() != (byte)MsgType.Snapshot) throw new ProtocolException("not a snapshot");
        var s = new Snapshot
        {
            Tick = r.U32(),
            BaseTick = r.U32(),
            AckSeq = r.U32(),
            ServerTickMicros = r.U16(),
            Phase = (RoundPhase)r.U8(),
            PhaseTicksLeft = r.U16(),
            Round = r.U16(),
            Own = new OwnState(r.I16(), r.I16(), r.I16(), r.I16(), r.U8(), r.U8(), r.U8(), (EntityFlags)r.U8(), r.U8(), r.U8()),
            PickupMask = r.U8(),
        };

        int slots = r.U8();
        EntityState?[] baseEntities = [];
        if (s.BaseTick != 0)
        {
            baseEntities = baseLookup(s.BaseTick) ?? throw new ProtocolException($"unknown delta base {s.BaseTick}");
        }

        s.Entities = new EntityState?[slots];
        Array.Copy(baseEntities, s.Entities, Math.Min(slots, baseEntities.Length));

        int count = r.U8();
        for (int n = 0; n < count; n++)
        {
            int slot = r.U8();
            byte mask = r.U8();
            if (slot >= slots) throw new ProtocolException("slot out of range");
            if ((mask & FRemoved) != 0)
            {
                s.Entities[slot] = null;
                continue;
            }

            var e = s.Entities[slot] ?? default;
            if ((mask & FPos) != 0) { e.X = r.I16(); e.Y = r.I16(); }
            if ((mask & FAim) != 0) e.Aim = r.U8();
            if ((mask & FHp) != 0) e.Hp = r.U8();
            if ((mask & FShield) != 0) e.Shield = r.U8();
            if ((mask & FFlags) != 0) e.Flags = (EntityFlags)r.U8();
            s.Entities[slot] = e;
        }

        int shots = r.U8();
        for (int n = 0; n < shots; n++) s.Shots.Add(new ShotWire(r.U8(), r.I16(), r.I16(), r.I16(), r.I16(), r.U8(), (ushort)(r.U8() * 2)));
        int kills = r.U8();
        for (int n = 0; n < kills; n++) s.Kills.Add(new PairWire(r.U8(), r.U8()));
        int picks = r.U8();
        for (int n = 0; n < picks; n++) s.PickupsTaken.Add(new PairWire(r.U8(), r.U8()));
        return s;
    }

    /// <summary>World units to the 1/16 wire grid. Sim positions are already on the grid, so this is exact.</summary>
    public static short ToWire(double v) => (short)Math.Clamp(Math.Floor(v * SimConstants.Quantum + 0.5), short.MinValue, short.MaxValue);

    public static double FromWire(short v) => v / SimConstants.Quantum;

    /// <summary>Aim vector to one byte (256 steps per turn). Display only; the sim never sees this.</summary>
    public static byte AimToByte(short ax, short ay) =>
        (byte)((int)Math.Round(Math.Atan2(ay, ax) / (2 * Math.PI) * 256) & 0xFF);
}
