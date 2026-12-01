using System.Net.WebSockets;
using System.Threading.Channels;
using Arena.Protocol;
using Arena.Sim;

namespace Arena.Server;

/// <summary>
/// One connected player. Thread rules: the receive loop calls <see cref="AddInputs"/> and
/// <see cref="Enqueue"/>; the tick thread owns Room/Slot, takes inputs and records sent snapshots;
/// the send loop drains the outbound channel.
/// </summary>
public sealed class ClientSession(WebSocket socket, string remoteIp)
{
    /// <summary>Messages waiting to be sent. Above this the client is too slow and gets dropped.</summary>
    public const int MaxPendingMessages = 150;

    /// <summary>Inputs buffered on the server. More than this adds latency, so the oldest are dropped.</summary>
    public const int MaxBufferedInputs = 4;

    /// <summary>
    /// If at least 2 inputs have been waiting for this many ticks in a row, one is dropped: the queue
    /// only absorbs jitter and never settles into a permanent extra delay.
    /// </summary>
    public const int QueueDrainTicks = 15;

    private const int SentHistory = 64;

    private readonly Channel<byte[]> _out = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Lock _inputLock = new();
    private readonly Queue<InputCmd> _inputs = new();
    private readonly uint[] _sentTicks = new uint[SentHistory];
    private readonly EntityState?[]?[] _sentEntities = new EntityState?[]?[SentHistory];
    private uint _lastQueuedSeq;
    private int _deepTicks;
    private int _pending;
    private volatile bool _lagCompensation = true;
    private long _ackTick;

    public WebSocket Socket { get; } = socket;
    public string RemoteIp { get; } = remoteIp;
    public string Name { get; set; } = "Pilot";
    public bool LagCompensation { get => _lagCompensation; set => _lagCompensation = value; }
    public uint AckTick => (uint)Interlocked.Read(ref _ackTick);
    public CancellationTokenSource Abort { get; } = new();

    // Tick-thread state
    public Room? Room { get; set; }
    public int Slot { get; set; } = -1;
    private readonly bool[] _inView = new bool[256];
    public bool InterestHas(int slot) => _inView[slot];
    public void SetInView(int slot, bool v) => _inView[slot] = v;

    public long InputsDropped;
    public long InputsStarved;

    public void Enqueue(byte[] message)
    {
        if (Interlocked.Increment(ref _pending) > MaxPendingMessages)
        {
            Abort.Cancel(); // slow consumer: let the connection handler close it
            return;
        }

        _out.Writer.TryWrite(message);
    }

    public void Complete() => _out.Writer.TryComplete();

    /// <summary>For tests: take a queued outbound message without a socket.</summary>
    internal bool TryTakeOutbound(out byte[] message)
    {
        if (!_out.Reader.TryRead(out message!)) return false;
        Interlocked.Decrement(ref _pending);
        return true;
    }

    public async Task SendLoopAsync(CancellationToken ct)
    {
        await foreach (var msg in _out.Reader.ReadAllAsync(ct))
        {
            await Socket.SendAsync(msg, WebSocketMessageType.Binary, endOfMessage: true, ct);
            Interlocked.Decrement(ref _pending);
        }
    }

    public void AddInputs(in InputMsg msg)
    {
        lock (_inputLock)
        {
            foreach (var cmd in msg.Commands.OrderBy(c => c.Seq))
            {
                if (cmd.Seq <= _lastQueuedSeq) continue; // duplicate from the redundancy window
                _inputs.Enqueue(cmd);
                _lastQueuedSeq = cmd.Seq;
            }

            while (_inputs.Count > MaxBufferedInputs * 2)
            {
                _inputs.Dequeue();
                InputsDropped++;
            }
        }

        // Only ever move the ack forward.
        long ack = msg.AckTick;
        long seen;
        while (ack > (seen = Interlocked.Read(ref _ackTick)) && Interlocked.CompareExchange(ref _ackTick, ack, seen) != seen) { }
    }

    /// <summary>One input per tick. Null when none arrived in time (the sim repeats the last one).</summary>
    public InputCmd? TakeInput()
    {
        lock (_inputLock)
        {
            while (_inputs.Count > MaxBufferedInputs)
            {
                _inputs.Dequeue();
                InputsDropped++;
            }

            if (_inputs.Count == 0)
            {
                InputsStarved++;
                _deepTicks = 0;
                return null;
            }

            _deepTicks = _inputs.Count >= 2 ? _deepTicks + 1 : 0;
            if (_deepTicks >= QueueDrainTicks)
            {
                _inputs.Dequeue();
                InputsDropped++;
                _deepTicks = 0;
            }

            return _inputs.Dequeue();
        }
    }

    public EntityState?[]? SentAt(uint tick)
    {
        if (tick == 0) return null;
        int i = (int)(tick % SentHistory);
        return _sentTicks[i] == tick ? _sentEntities[i] : null;
    }

    public void RecordSent(uint tick, EntityState?[] entities)
    {
        int i = (int)(tick % SentHistory);
        _sentTicks[i] = tick;
        _sentEntities[i] = entities;
    }
}
