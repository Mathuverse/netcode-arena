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
