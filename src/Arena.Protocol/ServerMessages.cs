namespace Arena.Protocol;

public enum ErrorCode : byte
{
    RoomNotFound = 1,
    RoomFull = 2,
    ServerFull = 3,
    BadMessage = 4,
    TooManyMessages = 5,
}

public readonly record struct WelcomeMsg(byte Slot, string RoomCode, bool IsPrivate, byte TickRate, byte MaxPlayers, uint ServerTick);

public readonly record struct RosterEntry(byte Slot, bool IsBot, string Name);

public readonly record struct ScoreEntry(byte Slot, ushort Kills, ushort Deaths);

public static class ServerMessages
{
    public static int WriteWelcome(Span<byte> buf, in WelcomeMsg m)
    {
        var w = new WireWriter(buf);
        w.U8((byte)MsgType.Welcome);
        w.U8(m.Slot);
        ClientMessages.WriteCode(ref w, m.RoomCode);
        w.U8(m.IsPrivate ? (byte)1 : (byte)0);
        w.U8(m.TickRate);
        w.U8(m.MaxPlayers);
        w.U32(m.ServerTick);
        return w.Length;
    }

    public static WelcomeMsg ReadWelcome(ref WireReader r) =>
        new(r.U8(), ClientMessages.ReadCode(ref r), r.U8() != 0, r.U8(), r.U8(), r.U32());

    /// <summary>Echoes the client's timestamp straight back, outside the tick loop, for RTT.</summary>
    public static int WritePong(Span<byte> buf, uint clientTimeMs)
    {
        var w = new WireWriter(buf);
        w.U8((byte)MsgType.Pong);
        w.U32(clientTimeMs);
        return w.Length;
    }

    public static int WriteRoster(Span<byte> buf, ReadOnlySpan<RosterEntry> entries)
    {
        var w = new WireWriter(buf);
        w.U8((byte)MsgType.Roster);
        w.U8((byte)entries.Length);
        foreach (var e in entries)
        {
            w.U8(e.Slot);
            w.U8(e.IsBot ? (byte)1 : (byte)0);
            w.Str(e.Name);
        }

        return w.Length;
    }

    public static RosterEntry[] ReadRoster(ref WireReader r)
    {
        var list = new RosterEntry[r.U8()];
        for (int i = 0; i < list.Length; i++) list[i] = new RosterEntry(r.U8(), r.U8() != 0, r.Str());
        return list;
    }

    public static int WriteScores(Span<byte> buf, ReadOnlySpan<ScoreEntry> entries)
    {
        var w = new WireWriter(buf);
        w.U8((byte)MsgType.Scores);
        w.U8((byte)entries.Length);
        foreach (var e in entries)
        {
            w.U8(e.Slot);
            w.U16(e.Kills);
            w.U16(e.Deaths);
        }

        return w.Length;
    }

    public static ScoreEntry[] ReadScores(ref WireReader r)
    {
        var list = new ScoreEntry[r.U8()];
        for (int i = 0; i < list.Length; i++) list[i] = new ScoreEntry(r.U8(), r.U16(), r.U16());
        return list;
    }

    public static int WriteError(Span<byte> buf, ErrorCode code)
    {
        buf[0] = (byte)MsgType.Error;
        buf[1] = (byte)code;
        return 2;
    }
}
