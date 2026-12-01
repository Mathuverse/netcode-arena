using System.Text.Json;
using Xunit.Abstractions;

namespace Arena.Server.Tests;

/// <summary>
/// Numbers for docs/adr/0002: the same snapshot (8 ships in a busy room) as our binary format, full
/// and as a delta, and as JSON. With ARENA_DUMP_SNAPSHOT set, the JSON is written there so the
/// MessagePack size can be measured with a MessagePack library (see the ADR).
/// </summary>
public class SizeComparisonTests(ITestOutputHelper output)
{
    [Fact]
    public void Binary_snapshots_are_far_smaller_than_json()
    {
        var room = new Room("SIZE", true, 8, 5000, 3, botFill: 8);
        var watcher = new ClientSession(null!, "w");
        room.Add(watcher);
        Snapshot? prev = null;
        Snapshot? cur = null;
        byte[]? curBytes = null;
        var history = new Dictionary<uint, EntityState?[]>();
        for (int t = 0; t < 300; t++)
        {
            room.Tick(0);
            while (watcher.TryTakeOutbound(out var m))
            {
                if (m[0] != (byte)MsgType.Snapshot) continue;
                var s = SnapshotCodec.Decode(m, k => history.GetValueOrDefault(k));
                history[s.Tick] = s.Entities;
                prev = cur;
                cur = s;
                curBytes = m;
            }
        }

        cur.ShouldNotBeNull();
        prev.ShouldNotBeNull();
        var buf = new byte[4096];
        int full = SnapshotCodec.Encode(buf, cur, null);
        int delta = SnapshotCodec.Encode(buf, cur, prev.Entities);
        var json = JsonSerializer.Serialize(new
        {
            cur.Tick, cur.BaseTick, cur.AckSeq, cur.ServerTickMicros, Phase = (int)cur.Phase, cur.PhaseTicksLeft, cur.Round,
            Own = new { cur.Own.X, cur.Own.Y, cur.Own.VX, cur.Own.VY, cur.Own.BoostTicks, cur.Own.Hp, cur.Own.Shield, Flags = (int)cur.Own.Flags, cur.Own.RespawnTicks, cur.Own.Cooldown },
            cur.PickupMask,
            Entities = cur.Entities.Select((e, i) => e is { } v ? new { Slot = i, v.X, v.Y, v.Aim, v.Hp, v.Shield, Flags = (int)v.Flags } : null).Where(e => e is not null),
            Shots = cur.Shots.Select(s => new { s.Shooter, s.X0, s.Y0, s.X1, s.Y1, s.Target }),
            Kills = cur.Kills.Select(k => new[] { k.A, k.B }),
            Pickups = cur.PickupsTaken.Select(k => new[] { k.A, k.B }),
        }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        int jsonBytes = System.Text.Encoding.UTF8.GetByteCount(json);
        output.WriteLine($"8 ships: binary full {full} B, binary delta {delta} B (as sent: {curBytes!.Length} B), JSON {jsonBytes} B");
        if (Environment.GetEnvironmentVariable("ARENA_DUMP_SNAPSHOT") is { Length: > 0 } path) File.WriteAllText(path, json);

        full.ShouldBeLessThan(jsonBytes / 3);
        delta.ShouldBeLessThanOrEqualTo(full);
    }
}
