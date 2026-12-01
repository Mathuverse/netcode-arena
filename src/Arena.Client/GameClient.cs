using System.Net.WebSockets;
using Arena.Protocol;
using Arena.Sim;

namespace Arena.Client;

public sealed class JoinFailedException(ErrorCode code) : Exception($"join failed: {code}")
{
    public ErrorCode Code { get; } = code;
}

/// <summary>
/// Headless game client over any WebSocket: joins, decodes delta snapshots, sends inputs with a
/// redundancy window. Used by the integration tests and the load tester. No prediction (bots don't need it).
/// </summary>
public sealed class GameClient(WebSocket socket) : IAsyncDisposable
{
    private const int History = 64;
    private readonly uint[] _histTicks = new uint[History];
    private readonly EntityState?[]?[] _histEntities = new EntityState?[]?[History];
    private readonly List<InputCmd> _unacked = [];
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<WelcomeMsg> _welcome = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _receiver;
    private uint _seq;

    public WebSocket Socket { get; } = socket;
    public WelcomeMsg Welcome { get; private set; }
    public volatile Snapshot? Latest;
    public RosterEntry[] Roster { get; private set; } = [];
    public ScoreEntry[] Scores { get; private set; } = [];
    public long BytesReceived;
    public long SnapshotsReceived;
    public long PongsReceived;
    public ErrorCode? LastError { get; private set; }
    public event Action<Snapshot>? SnapshotReceived;

    public async Task<WelcomeMsg> JoinAsync(JoinMsg join, CancellationToken ct = default)
    {
        var buf = new byte[64];
        int n = ClientMessages.WriteJoin(buf, join);
        await SendAsync(buf.AsMemory(0, n), ct);
        _receiver = Task.Run(() => ReceiveLoopAsync(_cts.Token), CancellationToken.None);
        Welcome = await _welcome.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        return Welcome;
    }

    /// <summary>Sends one new command plus the still-unacknowledged ones (up to 4 in all).</summary>
    public async Task SendInputAsync(sbyte moveX, sbyte moveY, short aimX, short aimY, bool fire, CancellationToken ct = default)
    {
        var latest = Latest;
        uint ackSeq = latest?.AckSeq ?? 0;
        uint viewTick = latest is null ? 0 : (latest.Tick > 3 ? latest.Tick - 3 : 0); // bots look ~100 ms back like a browser
        var cmd = new InputCmd(++_seq, moveX, moveY, aimX, aimY, fire ? Buttons.Fire : Buttons.None, viewTick);
        InputCmd[] window;
        lock (_unacked)
        {
            _unacked.RemoveAll(c => c.Seq <= ackSeq);
            _unacked.Add(cmd);
            if (_unacked.Count > ClientMessages.MaxCommandsPerMessage) _unacked.RemoveRange(0, _unacked.Count - ClientMessages.MaxCommandsPerMessage);
            window = [.. _unacked];
        }

        var buf = new byte[6 + window.Length * ClientMessages.CommandBytes];
        int n = ClientMessages.WriteInput(buf, latest?.Tick ?? 0, window);
        await SendAsync(buf.AsMemory(0, n), ct);
    }

    public async Task PingAsync(CancellationToken ct = default)
    {
        var buf = new byte[5];
        ClientMessages.WritePing(buf, (uint)Environment.TickCount);
        await SendAsync(buf, ct);
    }

    public async Task SendRawAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct = default) => await SendAsync(bytes, ct);

    private async Task SendAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct);
        try
        {
            await Socket.SendAsync(bytes, WebSocketMessageType.Binary, true, ct);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        var buf = new byte[8192];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int total = 0;
                ValueWebSocketReceiveResult res;
                do
                {
                    res = await Socket.ReceiveAsync(buf.AsMemory(total), ct);
                    if (res.MessageType == WebSocketMessageType.Close) return;
                    total += res.Count;
                }
                while (!res.EndOfMessage);

                Interlocked.Add(ref BytesReceived, total);
                Handle(buf.AsSpan(0, total));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
        {
        }
        finally
        {
            _welcome.TrySetException(new JoinFailedException(LastError ?? ErrorCode.BadMessage));
        }
    }

    private void Handle(ReadOnlySpan<byte> msg)
    {
        var r = new WireReader(msg[1..]);
        switch ((MsgType)msg[0])
        {
            case MsgType.Welcome:
                _welcome.TrySetResult(ServerMessages.ReadWelcome(ref r));
                break;
            case MsgType.Snapshot:
                var s = SnapshotCodec.Decode(msg, Lookup);
                int i = (int)(s.Tick % History);
                _histTicks[i] = s.Tick;
                _histEntities[i] = s.Entities;
                Latest = s;
                Interlocked.Increment(ref SnapshotsReceived);
                SnapshotReceived?.Invoke(s);
                break;
            case MsgType.Roster:
                Roster = ServerMessages.ReadRoster(ref r);
                break;
            case MsgType.Scores:
                Scores = ServerMessages.ReadScores(ref r);
                break;
            case MsgType.Pong:
                Interlocked.Increment(ref PongsReceived);
                break;
            case MsgType.Error:
                LastError = (ErrorCode)r.U8();
                _welcome.TrySetException(new JoinFailedException(LastError.Value));
                break;
        }
    }

    private EntityState?[]? Lookup(uint tick)
    {
        int i = (int)(tick % History);
        return _histTicks[i] == tick ? _histEntities[i] : null;
    }

    public static double ToWorld(short v) => v / SimConstants.Quantum;

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (Socket.State == WebSocketState.Open)
            {
                using var t = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", t.Token);
            }
        }
        catch
        {
            // already gone
        }

        _cts.Cancel();
        if (_receiver is not null) await _receiver.ConfigureAwait(false);
        Socket.Dispose();
        _cts.Dispose();
    }
}
