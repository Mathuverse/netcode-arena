using System.Buffers.Binary;
using System.Text;

namespace Arena.Protocol;

/// <summary>Message type, the first byte of every WebSocket binary frame.</summary>
public enum MsgType : byte
{
    // client -> server
    Join = 0x01,
    Input = 0x02,
    Settings = 0x03,
    Ping = 0x04,

    // server -> client
    Welcome = 0x81,
    Snapshot = 0x82,
    Pong = 0x83,
    Roster = 0x84,
    Error = 0x85,
    Scores = 0x86,
}

/// <summary>Little-endian writer over a caller-provided buffer. No allocation.</summary>
public ref struct WireWriter(Span<byte> buffer)
{
    private readonly Span<byte> _buf = buffer;
    public int Length { get; private set; }

    public readonly ReadOnlySpan<byte> Written => _buf[..Length];

    public void U8(byte v) => _buf[Length++] = v;
    public void I8(sbyte v) => _buf[Length++] = (byte)v;
    public void U16(ushort v) { BinaryPrimitives.WriteUInt16LittleEndian(_buf[Length..], v); Length += 2; }
    public void I16(short v) { BinaryPrimitives.WriteInt16LittleEndian(_buf[Length..], v); Length += 2; }
    public void U32(uint v) { BinaryPrimitives.WriteUInt32LittleEndian(_buf[Length..], v); Length += 4; }

    /// <summary>Length-prefixed UTF-8, at most 255 bytes.</summary>
    public void Str(string s)
    {
        int n = Encoding.UTF8.GetBytes(s, _buf[(Length + 1)..]);
        if (n > 255) throw new ArgumentException("string too long", nameof(s));
        _buf[Length] = (byte)n;
        Length += 1 + n;
    }

    /// <summary>Writes a byte now and returns its offset, to patch a count once it is known.</summary>
    public int Placeholder() { _buf[Length] = 0; return Length++; }

    public readonly void Patch(int offset, byte v) => _buf[offset] = v;
}

/// <summary>Little-endian reader. Throws <see cref="ProtocolException"/> on truncated input.</summary>
public ref struct WireReader(ReadOnlySpan<byte> buffer)
{
    private readonly ReadOnlySpan<byte> _buf = buffer;
    private int _pos;

    public readonly int Remaining => _buf.Length - _pos;

    private ReadOnlySpan<byte> Take(int n)
    {
        if (_pos + n > _buf.Length) throw new ProtocolException("message truncated");
        var s = _buf.Slice(_pos, n);
        _pos += n;
        return s;
    }

    public byte U8() => Take(1)[0];
    public sbyte I8() => (sbyte)Take(1)[0];
    public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
    public short I16() => BinaryPrimitives.ReadInt16LittleEndian(Take(2));
    public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    public string Str() { int n = U8(); return Encoding.UTF8.GetString(Take(n)); }
}

public sealed class ProtocolException(string message) : Exception(message);
