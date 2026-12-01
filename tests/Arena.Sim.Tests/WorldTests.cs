namespace Arena.Sim.Tests;

public class DeterminismTests
{
    private static World RunWorld(ulong seed, int players, int ticks, Action<World>? perTick = null)
    {
        var world = new World(ArenaMap.Default, 8, seed);
        var scripts = new InputScript[players];
        for (int i = 0; i < players; i++)
        {
            world.AddPlayer();
            scripts[i] = new InputScript(seed * 31 + (ulong)i, analog: i % 2 == 1);
        }

        var inputs = new InputCmd?[8];
        for (int t = 0; t < ticks; t++)
        {
            for (int i = 0; i < players; i++)
            {
                // Drop every 7th input of player 3 to exercise the "repeat last input" path.
                inputs[i] = i == 3 && t % 7 == 0 ? null : scripts[i].Next(world.Tick > 3 ? world.Tick - 3 : 0);
            }

            world.Step(inputs);
            perTick?.Invoke(world);
        }

        return world;
    }

    [Fact]
    public void Same_seed_and_inputs_give_the_same_state_every_tick_for_10000_ticks()
    {
        var hashesA = new List<ulong>();
        var hashesB = new List<ulong>();
        RunWorld(42, 6, 10_000, w => hashesA.Add(w.StateHash()));
        RunWorld(42, 6, 10_000, w => hashesB.Add(w.StateHash()));
        hashesA.ShouldBe(hashesB);
        hashesA.Distinct().Count().ShouldBeGreaterThan(9_000);
    }

    [Fact]
    public void A_different_seed_gives_a_different_game()
    {
        RunWorld(1, 6, 600).StateHash().ShouldNotBe(RunWorld(2, 6, 600).StateHash());
    }

    [Fact]
    public void The_long_run_actually_plays_the_game()
    {
        int shots = 0, kills = 0, pickups = 0;
        var w = RunWorld(42, 8, 10_000, w =>
        {
            shots += w.Shots.Count;
            kills += w.Kills.Count;
            pickups += w.PickupsTaken.Count;
        });
        shots.ShouldBeGreaterThan(1000);
        kills.ShouldBeGreaterThan(10);
        pickups.ShouldBeGreaterThan(10);
        w.Round.ShouldBe(2); // 10 000 ticks = one 5 400-tick round + intermission + part of the next
    }

    [Fact]
    public void Replaying_from_a_cloned_state_matches_the_continuous_run()
    {
        var world = new World(ArenaMap.Default, 8, 9);
        var scripts = Enumerable.Range(0, 5).Select(i => new InputScript((ulong)(100 + i))).ToArray();
        for (int i = 0; i < 5; i++) world.AddPlayer();

        var log = new List<InputCmd?[]>();
        World? checkpoint = null;
        for (int t = 0; t < 3000; t++)
        {
            if (t == 1000) checkpoint = world.Clone();
            var inputs = scripts.Select(s => (InputCmd?)s.Next(world.Tick > 2 ? world.Tick - 2 : 0)).Concat(new InputCmd?[3]).ToArray();
            if (t >= 1000) log.Add(inputs);
            world.Step(inputs);
        }

        var replay = checkpoint!;
        foreach (var inputs in log) replay.Step(inputs);
        replay.StateHash().ShouldBe(world.StateHash());
    }
}

public class CombatTests
{
    private static (World World, int Shooter, int Target) Duel()
    {
        var w = new World(ArenaMap.Default, 8, 1);
        int a = w.AddPlayer();
        int b = w.AddPlayer();
        foreach (var p in w.Players.Where(p => p.Active)) p.Protection = 0;
        w.Players[a].Motion = new MotionState(150, 150);
        w.Players[b].Motion = new MotionState(600, 150);
        return (w, a, b);
    }

    private static InputCmd?[] Inputs(int slot, InputCmd cmd)
    {
        var arr = new InputCmd?[8];
        arr[slot] = cmd;
        return arr;
    }

    [Fact]
    public void A_shot_along_the_aim_hits_the_first_ship()
    {
        var (w, a, b) = Duel();
        w.Step(Inputs(a, new InputCmd(1, 0, 0, 1000, 0, Buttons.Fire)));
        w.Shots.ShouldHaveSingleItem().Target.ShouldBe(b);
        w.Players[b].Hp.ShouldBe(SimConstants.MaxHp - SimConstants.ShotDamage);
    }

    [Fact]
    public void Walls_block_shots()
    {
        var (w, a, b) = Duel();
        w.Players[b].Motion = new MotionState(600, 300);   // behind the wall at x 520..560, y 240..380
        w.Players[a].Motion = new MotionState(400, 300);
        w.Step(Inputs(a, new InputCmd(1, 0, 0, 1000, 0, Buttons.Fire)));
        var shot = w.Shots.ShouldHaveSingleItem();
        shot.Target.ShouldBe(-1);
        shot.X1.ShouldBe(520, 0.001);
    }

    [Fact]
    public void Fire_rate_is_capped_by_the_server()
    {
        var (w, a, _) = Duel();
        int shots = 0;
        for (int t = 0; t < 30; t++)
        {
            w.Step(Inputs(a, new InputCmd((uint)t + 1, 0, 0, 0, 1000, Buttons.Fire)));
            shots += w.Shots.Count;
        }

        shots.ShouldBe(4); // ticks 1, 9, 17, 25
    }

    [Fact]
    public void Shield_absorbs_damage_before_health()
    {
        var (w, a, b) = Duel();
        w.Players[b].Shield = 50;
        w.Step(Inputs(a, new InputCmd(1, 0, 0, 1000, 0, Buttons.Fire)));
        w.Players[b].Shield.ShouldBe(25);
        w.Players[b].Hp.ShouldBe(SimConstants.MaxHp);
    }

    [Fact]
    public void Four_hits_kill_then_the_victim_respawns_protected()
    {
        var (w, a, b) = Duel();
        for (int t = 0; t < 25; t++) w.Step(Inputs(a, new InputCmd((uint)t + 1, 0, 0, 1000, 0, Buttons.Fire)));
        w.Players[b].Alive.ShouldBeFalse();
        w.Players[a].Kills.ShouldBe(1);
        w.Players[b].Deaths.ShouldBe(1);

        for (int t = 0; t < SimConstants.RespawnTicks; t++) w.Step(new InputCmd?[8]);
        w.Players[b].Alive.ShouldBeTrue();
        w.Players[b].Hp.ShouldBe(SimConstants.MaxHp);
        w.Players[b].Protection.ShouldBeGreaterThan(0);
    }

    /// <summary>
    /// The target crosses the shooter's line. The shooter fires 5 ticks after the moment they saw
    /// the target on the line: with lag compensation the server rewinds and it hits, without it misses.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Lag_compensation_hits_where_the_shooter_saw_the_target(bool lagComp, bool expectHit)
    {
        var (w, a, b) = Duel();
        w.Players[a].LagCompensation = lagComp;
        w.Players[b].Motion = new MotionState(600, 60);
        var down = new InputCmd(1, 0, 127, 0, 1, Buttons.None);

        // Find the tick when the target is closest to y = 150.
        var probe = w.Clone();
        uint seenTick = 0;
        double bestGap = double.MaxValue;
        for (int t = 0; t < 30; t++)
        {
            probe.Step(Inputs(b, down));
            double gap = Math.Abs(probe.Players[b].Motion.Y - 150);
            if (gap < bestGap) { bestGap = gap; seenTick = probe.Tick; }
        }

        while (w.Tick < seenTick + 4) w.Step(Inputs(b, down));

        var inputs = Inputs(b, down);
        inputs[a] = new InputCmd(1, 0, 0, 1000, 0, Buttons.Fire, ViewTick: seenTick);
        w.Step(inputs);

        var shot = w.Shots.ShouldHaveSingleItem();
        (shot.Target == b).ShouldBe(expectHit);
        Math.Abs(w.Players[b].Motion.Y - 150).ShouldBeGreaterThan(SimConstants.ShipRadius * 2); // it really moved on
    }

    [Fact]
    public void Rewind_is_capped_at_200_ms_of_lag_plus_the_interpolation_delay()
    {
        var (w, a, _) = Duel();
        for (int t = 0; t < 20; t++) w.Step(new InputCmd?[8]);
        w.Step(Inputs(a, new InputCmd(1, 0, 0, 1000, 0, Buttons.Fire, ViewTick: 1)));
        w.Shots.ShouldHaveSingleItem().RewindTicks.ShouldBe(SimConstants.MaxRewindTicks);
    }

    [Fact]
    public void Spawn_protection_ignores_damage()
    {
        var (w, a, b) = Duel();
        w.Players[b].Protection = 10;
        w.Step(Inputs(a, new InputCmd(1, 0, 0, 1000, 0, Buttons.Fire)));
        w.Players[b].Hp.ShouldBe(SimConstants.MaxHp);
    }
}

public class PickupAndRoundTests
{
    [Fact]
    public void Touching_a_pickup_applies_it_and_it_returns_after_15_s()
    {
        var w = new World(ArenaMap.Default, 8, 1);
        int a = w.AddPlayer();
        var spot = ArenaMap.Default.Pickups.First(p => p.Kind == PickupKind.Speed);
        int k = Array.IndexOf(ArenaMap.Default.Pickups, spot);
        w.Players[a].Motion = new MotionState(spot.X, spot.Y);
        w.Step(new InputCmd?[8]);
        w.PickupsTaken.ShouldHaveSingleItem().Kind.ShouldBe(PickupKind.Speed);
        w.Players[a].Motion.BoostTicks.ShouldBe(SimConstants.BoostTicks);
        w.PickupRespawn[k].ShouldBe(SimConstants.PickupRespawnTicks);

        w.Players[a].Motion = new MotionState(120, 120);
        for (int t = 0; t < SimConstants.PickupRespawnTicks; t++) w.Step(new InputCmd?[8]);
        w.PickupRespawn[k].ShouldBe(0);
    }

    [Fact]
    public void A_round_lasts_three_minutes_then_resets_scores_after_the_intermission()
    {
        var w = new World(ArenaMap.Default, 8, 1);
        int a = w.AddPlayer();
        w.Players[a].Kills = 5;
        for (int t = 0; t < SimConstants.RoundTicks; t++) w.Step(new InputCmd?[8]);
        w.Phase.ShouldBe(RoundPhase.Intermission);
        w.Players[a].Kills.ShouldBe(5);

        var before = w.Players[a].Motion;
        w.Step([new InputCmd(1, 127, 0, 1, 0, Buttons.Fire)]);
        w.Players[a].Motion.X.ShouldBe(before.X); // frozen during the scoreboard
        w.Shots.ShouldBeEmpty();

        for (int t = 1; t < SimConstants.IntermissionTicks; t++) w.Step(new InputCmd?[8]);
        w.Phase.ShouldBe(RoundPhase.Playing);
        w.Round.ShouldBe(2);
        w.Players[a].Kills.ShouldBe(0);
    }

    [Fact]
    public void A_full_room_refuses_more_players()
    {
        var w = new World(ArenaMap.Default, 8, 1);
        for (int i = 0; i < 8; i++) w.AddPlayer().ShouldBe(i);
        w.AddPlayer().ShouldBe(-1);
        w.RemovePlayer(3);
        w.AddPlayer().ShouldBe(3);
    }
}

public class IntermissionAckTests
{
    [Fact]
    public void Inputs_are_acknowledged_during_the_intermission()
    {
        var w = new World(ArenaMap.Default, 8, 1);
        int a = w.AddPlayer();
        for (int t = 0; t < SimConstants.RoundTicks; t++) w.Step(new InputCmd?[8]);
        w.Phase.ShouldBe(RoundPhase.Intermission);
        var inputs = new InputCmd?[8];
        inputs[a] = new InputCmd(77, 127, 0, 1, 0, Buttons.None);
        w.Step(inputs);
        w.Players[a].LastSeq.ShouldBe(77u);
    }
}
