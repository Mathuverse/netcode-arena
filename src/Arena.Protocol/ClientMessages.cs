using Arena.Sim;

namespace Arena.Protocol;

public enum JoinMode : byte { QuickPlay = 0, CreatePrivate = 1, JoinPrivate = 2 }

[Flags]
public enum ClientFlags : byte { None = 0, LagCompensation = 1 }

public readonly record struct JoinMsg(JoinMode Mode, string Code, string Name, ClientFlags Flags);

/// <summary>
/// Inputs travel in a sliding window: each message repeats the last few unacknowledged commands,
/// so a lost or late message costs nothing. AckTick is the newest snapshot the client has, the
/// base for the next delta.
/// </summary>
public readonly record struct InputMsg(uint AckTick, InputCmd[] Commands);

public static class ClientMessages
{
    public const int MaxCommandsPerMessage = 4;
    public const int MaxNameLength = 16;
    public const int MaxMessageBytes = 256;
    public const int CommandBytes = 16;

    public static int WriteJoin(Span<byte> buf, in JoinMsg m)
    {
        var w = new WireWriter(buf);
        w.U8((byte)MsgType.Join);
        w.U8((byte)m.Mode);
        WriteCode(ref w, m.Code);
        w.Str(m.Name);
        w.U8((byte)m.Flags);
        return w.Length;
    }

    public static JoinMsg ReadJoin(ref WireReader r)
    {
        var mode = (JoinMode)r.U8();
        if (mode > JoinMode.JoinPrivate) throw new ProtocolException("bad join mode");
        string code = ReadCode(ref r);
        string name = SanitizeName(r.Str());
        var flags = (ClientFlags)r.U8();
        return new JoinMsg(mode, code, name, flags);
    }

    public static int WriteInput(Span<byte> buf, uint ackTick, ReadOnlySpan<InputCmd> cmds)
    {
        var w = new WireWriter(buf);
        w.U8((byte)MsgType.Input);
        w.U32(ackTick);
        w.U8((byte)cmds.Length);
        foreach (var c in cmds)
        {
            w.U32(c.Seq);
            w.I8(c.MoveX);
            w.I8(c.MoveY);
            w.I16(c.AimX);
            w.I16(c.AimY);
            w.U8((byte)c.Buttons);
            w.U32(c.ViewTick);
            w.U8(c.ViewFrac);
        }

        return w.Length;
    }

    public static InputMsg ReadInput(ref WireReader r)
    {
        uint ack = r.U32();
        int n = r.U8();
        if (n is 0 or > MaxCommandsPerMessage) throw new ProtocolException("bad input count");
        var cmds = new InputCmd[n];
        for (int i = 0; i < n; i++)
        {
            uint seq = r.U32();
            // -128 would make a stick longer than 127 on one axis; clamp instead of trusting it.
            sbyte mx = Math.Max(r.I8(), (sbyte)-SimConstants.StickMax);
            sbyte my = Math.Max(r.I8(), (sbyte)-SimConstants.StickMax);
            short ax = r.I16();
            short ay = r.I16();
            var buttons = (Buttons)(r.U8() & (byte)Buttons.Fire);
            uint viewTick = r.U32();
            byte viewFrac = r.U8();
            cmds[i] = new InputCmd(seq, mx, my, ax, ay, buttons, viewTick, viewFrac);
        }

        return new InputMsg(ack, cmds);
    }

    public static int WriteSettings(Span<byte> buf, ClientFlags flags)
    {
        buf[0] = (byte)MsgType.Settings;
        buf[1] = (byte)flags;
        return 2;
    }

    public static int WritePing(Span<byte> buf, uint clientTimeMs)
    {
        var w = new WireWriter(buf);
        w.U8((byte)MsgType.Ping);
        w.U32(clientTimeMs);
        return w.Length;
    }

    /// <summary>Room codes: 4 letters from an alphabet without look-alikes (no I, O, 0, 1).</summary>
    public const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ";

    public static bool IsValidCode(string code) => code.Length == 4 && code.All(CodeAlphabet.Contains);

    internal static void WriteCode(ref WireWriter w, string code)
    {
        for (int i = 0; i < 4; i++) w.U8(i < code.Length ? (byte)code[i] : (byte)' ');
    }

    internal static string ReadCode(ref WireReader r)
    {
        Span<char> c = stackalloc char[4];
        for (int i = 0; i < 4; i++) c[i] = char.ToUpperInvariant((char)r.U8());
        return new string(c).Trim();
    }

    /// <summary>Printable characters only, trimmed, at most 16; empty becomes "Pilot".</summary>
    public static string SanitizeName(string raw)
    {
        var chars = raw.Where(ch => !char.IsControl(ch) && !char.IsSurrogate(ch) && ch != '​').Take(MaxNameLength).ToArray();
        var name = new string(chars).Trim();
        return name.Length == 0 ? "Pilot" : name;
    }
}
