using System.Collections.Concurrent;
using System.Net.WebSockets;
using Arena.Protocol;
using Microsoft.Extensions.Options;

namespace Arena.Server;

/// <summary>Accepts a WebSocket, waits for Join, then pumps messages until the client leaves.</summary>
public sealed class ConnectionHandler(GameLoop loop, IOptions<ArenaOptions> options, ILogger<ConnectionHandler> log)
{
    private const int MaxMessagesPerSecond = 100; // the client sends ~31 (30 inputs + a ping)
    private static readonly TimeSpan JoinTimeout = TimeSpan.FromSeconds(10);

    private readonly ArenaOptions _opt = options.Value;
    private readonly ConcurrentDictionary<string, int> _perIp = new();
    private int _total;

    public int Connections => Volatile.Read(ref _total);

    public bool IsOriginAllowed(string? origin)
    {
        if (string.IsNullOrEmpty(origin)) return true; // non-browser clients (load tester) send none
        if (_opt.AllowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase)) return true;
        return _opt.AllowLocalhostOrigins && Uri.TryCreate(origin, UriKind.Absolute, out var u) && u.IsLoopback;
    }

    public async Task HandleAsync(HttpContext ctx)
    {
        if (!ctx.WebSockets.IsWebSocketRequest)
        {
            ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        // Cross-site WebSocket hijacking guard: browsers always send Origin on a WebSocket handshake.
        if (!IsOriginAllowed(ctx.Request.Headers.Origin))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        string ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "?";
        int perIp = _perIp.AddOrUpdate(ip, 1, (_, n) => n + 1);
        int total = Interlocked.Increment(ref _total);
        try
        {
            if (perIp > _opt.MaxConnectionsPerIp || total > _opt.MaxRooms * _opt.MaxPlayersPerRoom + 16)
            {
                ctx.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                return;
            }

            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            await RunAsync(ws, ip, ctx.RequestAborted);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ProtocolException)
        {
            log.LogDebug(ex, "Connection from {Ip} ended", ip);
        }
        finally
        {
            Interlocked.Decrement(ref _total);
            if (_perIp.AddOrUpdate(ip, 0, (_, n) => n - 1) <= 0) _perIp.TryRemove(new KeyValuePair<string, int>(ip, 0));
        }
    }

    private async Task RunAsync(WebSocket ws, string ip, CancellationToken aborted)
    {
        var session = new ClientSession(ws, ip);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(aborted, session.Abort.Token);
        var ct = linked.Token;
        var buf = new byte[ClientMessages.MaxMessageBytes];

        // 1. Join
        using (var joinTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            joinTimeout.CancelAfter(JoinTimeout);
            int n = await ReceiveAsync(ws, buf, joinTimeout.Token);
            if (n <= 0 || buf[0] != (byte)MsgType.Join)
            {
                await CloseAsync(ws, WebSocketCloseStatus.PolicyViolation, "join first");
                return;
            }

            var r = new WireReader(buf.AsSpan(1, n - 1));
            var join = ClientMessages.ReadJoin(ref r);
            if (join.Mode == JoinMode.JoinPrivate && !ClientMessages.IsValidCode(join.Code))
            {
                await SendErrorAsync(ws, ErrorCode.RoomNotFound);
                return;
            }

            var result = await loop.JoinAsync(session, join);
            if (result.Error is { } err)
            {
                await SendErrorAsync(ws, err);
                return;
            }
        }

        // 2. Pump
        var sender = session.SendLoopAsync(ct);
        try
        {
            long windowStart = Environment.TickCount64;
            int inWindow = 0;
            while (!ct.IsCancellationRequested)
            {
                int n = await ReceiveAsync(ws, buf, ct);
                if (n < 0) break; // closed
                if (n == 0) continue;

                long now = Environment.TickCount64;
                if (now - windowStart >= 1000) { windowStart = now; inWindow = 0; }
                if (++inWindow > MaxMessagesPerSecond)
                {
                    session.Enqueue([(byte)MsgType.Error, (byte)ErrorCode.TooManyMessages]);
                    break;
                }

                var r = new WireReader(buf.AsSpan(1, n - 1));
                switch ((MsgType)buf[0])
                {
                    case MsgType.Input:
                        session.AddInputs(ClientMessages.ReadInput(ref r));
                        break;
                    case MsgType.Settings:
                        session.LagCompensation = (((ClientFlags)r.U8()) & ClientFlags.LagCompensation) != 0;
                        break;
                    case MsgType.Ping:
                        var pong = new byte[5];
                        ServerMessages.WritePong(pong, r.U32());
                        session.Enqueue(pong);
                        break;
                    default:
                        throw new ProtocolException($"unexpected message {buf[0]}");
                }
            }
        }
        finally
        {
            loop.Leave(session);
            session.Complete();
            try { await sender.WaitAsync(TimeSpan.FromSeconds(1)); } catch { /* socket already gone */ }
            await CloseAsync(ws, WebSocketCloseStatus.NormalClosure, "bye");
        }
    }

    /// <summary>Reads one whole message. Returns its length, or -1 when the socket closed. Oversized messages throw.</summary>
    private static async Task<int> ReceiveAsync(WebSocket ws, byte[] buf, CancellationToken ct)
    {
        int total = 0;
        while (true)
        {
            if (total >= buf.Length) throw new ProtocolException("message too large");
            var res = await ws.ReceiveAsync(buf.AsMemory(total), ct);
            if (res.MessageType == WebSocketMessageType.Close) return -1;
            if (res.MessageType != WebSocketMessageType.Binary) throw new ProtocolException("binary only");
            total += res.Count;
            if (res.EndOfMessage) return total;
        }
    }

    private static async Task SendErrorAsync(WebSocket ws, ErrorCode code)
    {
        await ws.SendAsync(new byte[] { (byte)MsgType.Error, (byte)code }, WebSocketMessageType.Binary, true, CancellationToken.None);
        await CloseAsync(ws, WebSocketCloseStatus.PolicyViolation, code.ToString());
    }

    private static async Task CloseAsync(WebSocket ws, WebSocketCloseStatus status, string reason)
    {
        if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try { await ws.CloseOutputAsync(status, reason, cts.Token); } catch { /* best effort */ }
        }
    }
}
