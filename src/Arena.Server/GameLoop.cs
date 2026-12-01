using System.Collections.Concurrent;
using System.Diagnostics;
using Arena.Protocol;
using Arena.Sim;
using Microsoft.Extensions.Options;

namespace Arena.Server;

public readonly record struct JoinResult(Room? Room, int Slot, ErrorCode? Error);

/// <summary>
/// The fixed 30 Hz loop. One dedicated thread steps every room, so a room's state is only ever
/// touched by that thread; connections talk to it through a command queue.
/// </summary>
public sealed class GameLoop(IOptions<ArenaOptions> options, ILogger<GameLoop> log) : IHostedService, IDisposable
{
    private readonly ArenaOptions _opt = options.Value;
    private readonly ConcurrentQueue<Action> _commands = new();
    private readonly List<Room> _rooms = [];
    private readonly CancellationTokenSource _stop = new();
    private Thread? _thread;
    private ulong _seed = (ulong)Random.Shared.NextInt64();

    public TickMetrics Metrics { get; } = new();
    public bool IsReady => Metrics.Ticks > 0 && _thread is { IsAlive: true };

    /// <summary>Snapshot of the rooms for the HTTP API (copied on the tick thread).</summary>
    public volatile IReadOnlyList<RoomInfo> RoomList = [];

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _thread = new Thread(Run) { Name = "arena-tick", IsBackground = true, Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _stop.Cancel();
        _thread?.Join(TimeSpan.FromSeconds(2));
        return Task.CompletedTask;
    }

    public void Dispose() => _stop.Dispose();

    public Task<JoinResult> JoinAsync(ClientSession session, JoinMsg join)
    {
        var tcs = new TaskCompletionSource<JoinResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _commands.Enqueue(() => tcs.SetResult(Join(session, join)));
        return tcs.Task;
    }

    public void Leave(ClientSession session) => _commands.Enqueue(() => session.Room?.Remove(session));

    private JoinResult Join(ClientSession session, JoinMsg join)
    {
        session.Name = join.Name;
        session.LagCompensation = (join.Flags & ClientFlags.LagCompensation) != 0;
        Room? room;
        switch (join.Mode)
        {
            case JoinMode.JoinPrivate:
                room = _rooms.FirstOrDefault(r => r.Code == join.Code);
                if (room is null) return new JoinResult(null, -1, ErrorCode.RoomNotFound);
                if (room.FreeSlots == 0) return new JoinResult(null, -1, ErrorCode.RoomFull);
                break;
            case JoinMode.CreatePrivate:
                room = CreateRoom(isPrivate: true);
                if (room is null) return new JoinResult(null, -1, ErrorCode.ServerFull);
                break;
            default:
                // Quick play: the public room with the most humans that still has a free slot.
                room = _rooms.Where(r => !r.IsPrivate && r.FreeSlots > 0).OrderByDescending(r => r.Humans).FirstOrDefault()
                       ?? CreateRoom(isPrivate: false);
                if (room is null) return new JoinResult(null, -1, ErrorCode.ServerFull);
                break;
        }

        int slot = room.Add(session);
        if (slot < 0) return new JoinResult(null, -1, ErrorCode.RoomFull);

        Span<byte> buf = stackalloc byte[32];
        int n = ServerMessages.WriteWelcome(buf, new WelcomeMsg(
            (byte)slot, room.Code, room.IsPrivate, SimConstants.TickRate, (byte)room.World.MaxPlayers, room.World.Tick));
        room.Send(session, buf[..n]);
        log.LogInformation("Player joined room {Room} slot {Slot} ({Humans} humans, {Rooms} rooms)", room.Code, slot, room.Humans, _rooms.Count);
        return new JoinResult(room, slot, null);
    }

    private Room? CreateRoom(bool isPrivate)
    {
        if (_rooms.Count >= _opt.MaxRooms) return null;
        string code;
        do
        {
            code = string.Create(4, Random.Shared, (span, rng) =>
            {
                for (int i = 0; i < span.Length; i++) span[i] = ClientMessages.CodeAlphabet[rng.Next(ClientMessages.CodeAlphabet.Length)];
            });
        }
        while (_rooms.Any(r => r.Code == code));

        var room = new Room(code, isPrivate, _opt.MaxPlayersPerRoom, _opt.InterestRadius, _seed++, _opt.BotFill);
        _rooms.Add(room);
        return room;
    }

    private void Run()
    {
        long period = Stopwatch.Frequency / SimConstants.TickRate;
        long next = Stopwatch.GetTimestamp();
        ushort lastMicros = 0;
        while (!_stop.IsCancellationRequested)
        {
            long now = Stopwatch.GetTimestamp();
            if (now < next)
            {
                // Sleep through the wait in whole milliseconds and only yield for the last
                // sub-millisecond: no busy spin (the homelab container has 1 CPU). Costs up to ~1 ms of tick jitter.
                long ms = (next - now) * 1000 / Stopwatch.Frequency;
                if (ms >= 1) Thread.Sleep((int)ms);
                else Thread.Yield();
                continue;
            }

            next += period;
            if (now - next > period * 5)
            {
                next = now + period; // fell far behind (debugger, sleep): do not try to catch up
                Metrics.Overruns++;
            }

            long start = Stopwatch.GetTimestamp();
            try
            {
                while (_commands.TryDequeue(out var cmd)) cmd();
                foreach (var room in _rooms) room.Tick(lastMicros);
                _rooms.RemoveAll(r => r.Humans == 0);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Tick failed");
            }

            long elapsed = Stopwatch.GetTimestamp() - start;
            double micros = elapsed * 1_000_000.0 / Stopwatch.Frequency;
            lastMicros = (ushort)Math.Min(micros, ushort.MaxValue);
            Metrics.Record(micros, _rooms);
            if (Metrics.Ticks % SimConstants.TickRate == 0)
            {
                RoomList = _rooms.Select(r => new RoomInfo(r.IsPrivate ? null : r.Code, r.IsPrivate, r.Humans, r.Bots, r.World.MaxPlayers)).ToList();
            }
        }
    }
}

public sealed record RoomInfo(string? Code, bool IsPrivate, int Humans, int Bots, int MaxPlayers);
