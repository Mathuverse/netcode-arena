using System.Text.Json;
using System.Text.Json.Nodes;

namespace Arena.Server.Tests;

public class ProtocolTests
{
    internal static Snapshot SampleFull() => new()
    {
        Tick = 100,
        AckSeq = 42,
        ServerTickMicros = 1234,
        Phase = RoundPhase.Playing,
        PhaseTicksLeft = 5000,
        Round = 3,
        Own = new OwnState(1920, 1920, -64, 320, 12, 75, 50, EntityFlags.Alive | EntityFlags.Shielded, 0, 3),
        PickupMask = 0b1011,
        Entities =
        [
            new EntityState(1920, 1920, 64, 75, 50, EntityFlags.Alive | EntityFlags.Shielded),
            null,
            new EntityState(16000, 8000, 200, 100, 0, EntityFlags.Alive | EntityFlags.Protected),
            new EntityState(-5, 25000, 0, 0, 0, EntityFlags.None),
            null, null, null, null,
        ],
        Shots = [new ShotWire(0, 1920, 1920, 9000, 1920, 2, 268), new ShotWire(2, 16000, 8000, 100, 100, SnapshotCodec.NoTarget)],
        Kills = [new PairWire(0, 3)],
        PickupsTaken = [new PairWire(2, 1)],
    };

    internal static Snapshot SampleDelta()
    {
        var s = SampleFull();
        s.Tick = 103;
        s.BaseTick = 100;
        s.AckSeq = 45;
        s.Entities = (EntityState?[])s.Entities.Clone();
        s.Entities[0] = s.Entities[0]!.Value with { X = 1936 };                   // moved
        s.Entities[3] = null;                                                     // left view
        s.Entities[5] = new EntityState(800, 800, 1, 100, 0, EntityFlags.Alive);  // entered view
        s.Shots = [];
        s.Kills = [];
        s.PickupsTaken = [];
        return s;
    }

    private static Snapshot RoundTrip(Snapshot s, EntityState?[]? baseEntities)
    {
        var buf = new byte[1500];
        int n = SnapshotCodec.Encode(buf, s, baseEntities);
        return SnapshotCodec.Decode(buf.AsSpan(0, n), t => t == s.BaseTick ? baseEntities : null);
    }

    [Fact]
    public void Full_snapshot_round_trips()
    {
        var s = SampleFull();
        var d = RoundTrip(s, null);
        d.Tick.ShouldBe(100u);
        d.BaseTick.ShouldBe(0u);
        d.Own.ShouldBe(s.Own);
        d.PickupMask.ShouldBe(s.PickupMask);
        d.Entities.ShouldBe(s.Entities);
        d.Shots.ShouldBe(s.Shots);
        d.Kills.ShouldBe(s.Kills);
        d.PickupsTaken.ShouldBe(s.PickupsTaken);
    }

    [Fact]
    public void Delta_snapshot_carries_only_changes_and_rebuilds_the_full_state()
    {
        var full = SampleFull();
        var delta = SampleDelta();
        var buf = new byte[1500];
        int fullBytes = SnapshotCodec.Encode(buf, delta, null);
        int deltaBytes = SnapshotCodec.Encode(buf, delta, full.Entities);
        deltaBytes.ShouldBeLessThan(fullBytes);

        var d = SnapshotCodec.Decode(buf.AsSpan(0, deltaBytes), t => t == 100 ? full.Entities : null);
        d.Entities.ShouldBe(delta.Entities);
    }

    [Fact]
    public void An_unchanged_world_costs_almost_nothing()
    {
        var full = SampleFull();
        var same = SampleFull();
        same.Tick = 101;
        same.BaseTick = 100;
        same.Shots = []; same.Kills = []; same.PickupsTaken = [];
        var buf = new byte[1500];
        // header 20 + own 14 + pickups 1 + slots/count 2 + 3 event counts = 40
        SnapshotCodec.Encode(buf, same, full.Entities).ShouldBe(40);
    }

    [Fact]
    public void Unknown_delta_base_is_rejected()
    {
        var buf = new byte[1500];
        int n = SnapshotCodec.Encode(buf, SampleDelta(), SampleFull().Entities);
        Should.Throw<ProtocolException>(() => SnapshotCodec.Decode(buf.AsSpan(0, n), _ => null));
    }

    [Fact]
    public void Truncated_messages_throw_instead_of_reading_garbage()
    {
        var buf = new byte[1500];
        int n = SnapshotCodec.Encode(buf, SampleFull(), null);
        for (int cut = 1; cut < n; cut += 7)
        {
            Should.Throw<ProtocolException>(() => SnapshotCodec.Decode(buf.AsSpan(0, cut), _ => null));
        }
    }

    [Fact]
    public void Input_messages_round_trip_and_hostile_values_are_clamped()
    {
        var buf = new byte[256];
        var cmds = new[] { new InputCmd(7, -128, 127, -1000, 999, (Buttons)0xFF, 99, 128) };
        int n = ClientMessages.WriteInput(buf, 55, cmds);
        var r = new WireReader(buf.AsSpan(1, n - 1));
        var msg = ClientMessages.ReadInput(ref r);
        msg.AckTick.ShouldBe(55u);
        var c = msg.Commands.ShouldHaveSingleItem();
        c.MoveX.ShouldBe((sbyte)-127);
        c.Buttons.ShouldBe(Buttons.Fire);
        c.ViewTick.ShouldBe(99u);
        c.ViewFrac.ShouldBe((byte)128);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void Input_count_must_be_between_1_and_4(int count)
    {
        var buf = new byte[256];
        int n = ClientMessages.WriteInput(buf, 1, new InputCmd[count]);
        Should.Throw<ProtocolException>(() =>
        {
            var r = new WireReader(buf.AsSpan(1, n - 1));
            ClientMessages.ReadInput(ref r);
        });
    }

    [Fact]
    public void Names_are_sanitised()
    {
        ClientMessages.SanitizeName("  \u0007Ace\nPilot  ").ShouldBe("AcePilot");
        ClientMessages.SanitizeName("").ShouldBe("Pilot");
        ClientMessages.SanitizeName(new string('x', 40)).Length.ShouldBe(16);
    }

    [Fact]
    public void Room_codes_use_letters_without_look_alikes()
    {
        ClientMessages.IsValidCode("KQZT").ShouldBeTrue();
        ClientMessages.IsValidCode("KQ0T").ShouldBeFalse();
        ClientMessages.IsValidCode("KIOT").ShouldBeFalse();
        ClientMessages.IsValidCode("KQZ").ShouldBeFalse();
    }
}

/// <summary>
/// Writes (UPDATE_GOLDEN=1) or checks fixtures/golden/protocol.json: messages encoded by C# as hex.
/// web/src/net/protocol.test.ts decodes server messages from it and must encode client messages
/// to the same bytes.
/// </summary>
public class ProtocolGoldenTests
{
    private static string Hex(Func<byte[], int> write)
    {
        var buf = new byte[1500];
        return Convert.ToHexStringLower(buf, 0, write(buf));
    }

    private static JsonObject Generate()
    {
        var full = ProtocolTests.SampleFull();
        var delta = ProtocolTests.SampleDelta();
        var json = JsonSerializer.SerializeToNode(new
        {
            note = "Generated by tests/Arena.Server.Tests/ProtocolTests.cs (UPDATE_GOLDEN=1 dotnet test). Do not edit.",
            welcome = Hex(b => ServerMessages.WriteWelcome(b, new WelcomeMsg(3, "KQZT", true, 30, 8, 123456))),
            roster = Hex(b => ServerMessages.WriteRoster(b, [new RosterEntry(0, false, "Mathu"), new RosterEntry(2, true, "Bot Vega"), new RosterEntry(3, false, "Élodie")])),
            scores = Hex(b => ServerMessages.WriteScores(b, [new ScoreEntry(0, 12, 3), new ScoreEntry(2, 300, 65535)])),
            pong = Hex(b => ServerMessages.WritePong(b, 4_000_000_000)),
            error = Hex(b => ServerMessages.WriteError(b, ErrorCode.RoomFull)),
            snapshotFull = Hex(b => SnapshotCodec.Encode(b, full, null)),
            snapshotDelta = Hex(b => SnapshotCodec.Encode(b, delta, full.Entities)),
            // Client messages: the TS encoder must produce exactly these bytes.
            join = Hex(b => ClientMessages.WriteJoin(b, new JoinMsg(JoinMode.JoinPrivate, "KQZT", "Élodie", ClientFlags.LagCompensation))),
            input = Hex(b => ClientMessages.WriteInput(b, 987654,
            [
                new InputCmd(41, 127, -127, 300, -200, Buttons.None, 1000, 0),
                new InputCmd(42, 0, 90, -32768, 32767, Buttons.Fire, 1001, 255),
            ])),
            settings = Hex(b => ClientMessages.WriteSettings(b, ClientFlags.None)),
            ping = Hex(b => ClientMessages.WritePing(b, 123456789)),
        })!.AsObject();
        return json;
    }

    [Fact]
    public void Protocol_matches_the_committed_golden_bytes()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "global.json"))) dir = dir.Parent;
        var path = Path.Combine(dir!.FullName, "fixtures", "golden", "protocol.json");
        var text = Generate().ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1" || !File.Exists(path))
        {
            File.WriteAllText(path, text + "\n");
        }

        File.ReadAllText(path).TrimEnd().ShouldBe(text);
    }
}
