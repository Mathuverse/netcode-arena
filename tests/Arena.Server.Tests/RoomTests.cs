namespace Arena.Server.Tests;

public class RoomTests
{
    private static (Room Room, ClientSession A, ClientSession B) TwoPlayers()
    {
        var room = new Room("TEST", isPrivate: true, maxPlayers: 8, interestRadius: 500, seed: 1);
        var a = new ClientSession(null!, "a");
        var b = new ClientSession(null!, "b");
        room.Add(a);
        room.Add(b);
        return (room, a, b);
    }

    private static Snapshot LastSnapshot(ClientSession s)
    {
        Snapshot? last = null;
        var history = new Dictionary<uint, EntityState?[]>();
        while (s.TryTakeOutbound(out var msg))
        {
            if (msg[0] != (byte)MsgType.Snapshot) continue;
            last = SnapshotCodec.Decode(msg, t => history.GetValueOrDefault(t));
            history[last.Tick] = last.Entities;
        }

        return last ?? throw new InvalidOperationException("no snapshot");
    }

    [Fact]
    public void Far_players_are_not_sent_and_come_back_into_view_when_close()
    {
        var (room, a, b) = TwoPlayers();
        room.World.Players[a.Slot].Motion = new MotionState(100, 100);
        room.World.Players[b.Slot].Motion = new MotionState(1500, 900);
        room.Tick(0);
        var snap = LastSnapshot(a);
        snap.Entities[a.Slot].ShouldNotBeNull();
        snap.Entities[b.Slot].ShouldBeNull();

        room.World.Players[b.Slot].Motion = new MotionState(400, 100); // 300 away
        room.Tick(0);
        LastSnapshot(a).Entities[b.Slot].ShouldNotBeNull();

        // Hysteresis: 520 away is outside 500 but inside 550, so it stays in view.
        room.World.Players[b.Slot].Motion = new MotionState(620, 100);
        room.Tick(0);
        LastSnapshot(a).Entities[b.Slot].ShouldNotBeNull();
    }

    [Fact]
    public void Area_of_interest_shrinks_snapshots()
    {
        var room = new Room("TEST", true, 8, 500, 1);
        var sessions = Enumerable.Range(0, 8).Select(i => new ClientSession(null!, "x")).ToArray();
        foreach (var s in sessions) room.Add(s);
        for (int i = 0; i < 8; i++) room.World.Players[i].Motion = new MotionState(100 + i * 200, 500);
        room.Tick(0);
        var near = 0;
        while (sessions[0].TryTakeOutbound(out var m)) if (m[0] == (byte)MsgType.Snapshot) near = m.Length;
        var everyone = new Room("TEST", true, 8, 5000, 1);
        var all = Enumerable.Range(0, 8).Select(i => new ClientSession(null!, "x")).ToArray();
        foreach (var s in all) everyone.Add(s);
        for (int i = 0; i < 8; i++) everyone.World.Players[i].Motion = new MotionState(100 + i * 200, 500);
        everyone.Tick(0);
        var far = 0;
        while (all[0].TryTakeOutbound(out var m)) if (m[0] == (byte)MsgType.Snapshot) far = m.Length;
        near.ShouldBeLessThan(far);
    }
}

public class InputQueueTests
{
    private static InputMsg Msg(uint seq) => new(0, [new InputCmd(seq, 0, 0, 1, 0, Buttons.None)]);

    [Fact]
    public void A_queue_that_stays_deep_is_drained_by_one()
    {
        var s = new ClientSession(null!, "x");
        uint seq = 0;
        s.AddInputs(Msg(++seq));
        s.AddInputs(Msg(++seq));
        s.AddInputs(Msg(++seq)); // 3 waiting
        for (int t = 0; t < ClientSession.QueueDrainTicks + 2; t++)
        {
            s.AddInputs(Msg(++seq)); // one arrives per tick, one is taken: stays at 3
            s.TakeInput();
        }

        s.InputsDropped.ShouldBe(1);
    }

    [Fact]
    public void Duplicates_from_the_redundancy_window_are_ignored()
    {
        var s = new ClientSession(null!, "x");
        s.AddInputs(new InputMsg(0, [new InputCmd(1, 0, 0, 1, 0, Buttons.None), new InputCmd(2, 0, 0, 1, 0, Buttons.None)]));
        s.AddInputs(new InputMsg(0, [new InputCmd(2, 0, 0, 1, 0, Buttons.None), new InputCmd(3, 0, 0, 1, 0, Buttons.None)]));
        s.TakeInput()!.Value.Seq.ShouldBe(1u);
        s.TakeInput()!.Value.Seq.ShouldBe(2u);
        s.TakeInput()!.Value.Seq.ShouldBe(3u);
        s.TakeInput().ShouldBeNull();
    }
}

public class BotTests
{
    [Fact]
    public void Bots_fill_a_room_for_a_lone_player_and_make_way_for_humans()
    {
        var room = new Room("TEST", true, 8, 950, 1, botFill: 6);
        var humans = new List<ClientSession>();
        void Join() { var s = new ClientSession(null!, "h"); room.Add(s).ShouldBeGreaterThanOrEqualTo(0); humans.Add(s); room.Tick(0); }

        Join();
        room.Bots.ShouldBe(5);
        for (int i = 0; i < 7; i++) Join(); // 8 humans: no room for bots
        room.Bots.ShouldBe(0);
        room.Humans.ShouldBe(8);

        foreach (var h in humans.Skip(1)) room.Remove(h);
        room.Tick(0);
        room.Bots.ShouldBe(5);

        room.Remove(humans[0]);
        room.Tick(0);
        room.Bots.ShouldBe(0);
    }

    [Fact]
    public void A_human_can_join_a_room_full_of_bots()
    {
        var room = new Room("TEST", true, 8, 950, 1, botFill: 8);
        room.Add(new ClientSession(null!, "a"));
        room.Tick(0);
        room.Bots.ShouldBe(7);
        room.World.ActiveCount.ShouldBe(8);
        room.Add(new ClientSession(null!, "b")).ShouldBeGreaterThanOrEqualTo(0);
        room.Humans.ShouldBe(2);
    }

    [Fact]
    public void Bots_fight_each_other_over_a_full_round()
    {
        var room = new Room("TEST", true, 8, 950, 7, botFill: 8);
        var watcher = new ClientSession(null!, "w");
        room.Add(watcher);
        int shots = 0, kills = 0, pickups = 0;
        for (int t = 0; t < SimConstants.RoundTicks; t++)
        {
            room.Tick(0);
            shots += room.World.Shots.Count;
            kills += room.World.Kills.Count;
            pickups += room.World.PickupsTaken.Count;
            while (watcher.TryTakeOutbound(out _)) { }
        }

        // The idle human gets shot too; bots must move, aim, hit and use pickups.
        shots.ShouldBeGreaterThan(300);
        kills.ShouldBeGreaterThan(10);
        pickups.ShouldBeGreaterThan(3);
        var hitRate = room.World.Players.Sum(p => p.Kills);
        hitRate.ShouldBeGreaterThan(10);
    }
}
