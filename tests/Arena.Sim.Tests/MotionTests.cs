namespace Arena.Sim.Tests;

public class MotionTests
{
    private static readonly ArenaMap Map = ArenaMap.Default;

    private static MotionState Run(MotionState m, InputCmd cmd, int ticks)
    {
        for (int i = 0; i < ticks; i++) Motion.Step(ref m, cmd, Map);
        return m;
    }

    private static double Speed(MotionState m) => Math.Sqrt(m.VX * m.VX + m.VY * m.VY);

    [Fact]
    public void Map_loads_from_the_shared_file()
    {
        Map.Name.ShouldBe("Foundry");
        Map.Walls.Length.ShouldBe(13);
        Map.Spawns.Length.ShouldBe(8);
        Map.Pickups.Length.ShouldBe(4);
    }

    [Fact]
    public void Full_stick_reaches_max_speed_and_no_more()
    {
        var m = Run(new MotionState(120, 500), new InputCmd(1, 127, 0, 1, 0, Buttons.None), 20);
        Speed(m).ShouldBe(SimConstants.MaxSpeed, 1.0 / 16);
    }

    [Fact]
    public void Diagonal_is_not_faster_than_straight()
    {
        var straight = Run(new MotionState(800, 300), new InputCmd(1, 127, 0, 1, 0, Buttons.None), 5);
        var diagonal = Run(new MotionState(800, 300), new InputCmd(1, 127, 127, 1, 0, Buttons.None), 5);
        Speed(diagonal).ShouldBe(Speed(straight), 0.2);
    }

    [Fact]
    public void Boost_raises_the_cap_and_runs_out()
    {
        var m = new MotionState(120, 500) { BoostTicks = 10 };
        m = Run(m, new InputCmd(1, 127, 0, 1, 0, Buttons.None), 10);
        Speed(m).ShouldBeGreaterThan(SimConstants.MaxSpeed);
        m.BoostTicks.ShouldBe(0);
        m = Run(m, new InputCmd(1, 127, 0, 1, 0, Buttons.None), 3);
        Speed(m).ShouldBe(SimConstants.MaxSpeed, 1.0 / 16);
    }

    [Fact]
    public void Releasing_the_stick_comes_to_a_full_stop()
    {
        var m = Run(new MotionState(800, 300), new InputCmd(1, 127, 0, 1, 0, Buttons.None), 10);
        m = Run(m, new InputCmd(2, 0, 0, 1, 0, Buttons.None), 60);
        m.VX.ShouldBe(0);
        m.VY.ShouldBe(0);
    }

    [Fact]
    public void Walls_stop_the_ship_at_its_radius()
    {
        // Drive left into the outer wall at x = 0.
        var m = Run(new MotionState(100, 500), new InputCmd(1, -127, 0, 1, 0, Buttons.None), 90);
        m.X.ShouldBe(SimConstants.ShipRadius);
        m.VX.ShouldBe(0);
    }

    [Fact]
    public void Ship_slides_along_a_wall()
    {
        // Push diagonally into the top wall: vertical speed dies, horizontal speed survives.
        var m = Run(new MotionState(300, 40), new InputCmd(1, 127, -127, 1, 0, Buttons.None), 30);
        m.Y.ShouldBe(SimConstants.ShipRadius);
        m.VX.ShouldBeGreaterThan(100);
    }

    [Fact]
    public void State_always_stays_on_the_grid_and_inside_the_arena()
    {
        var script = new InputScript(7, analog: true);
        var m = new MotionState(120, 120);
        for (int i = 0; i < 20_000; i++)
        {
            Motion.Step(ref m, script.Next(), Map);
            (m.X * 16).ShouldBe(Math.Floor(m.X * 16));
            (m.VY * 16).ShouldBe(Math.Floor(m.VY * 16));
            m.X.ShouldBeInRange(SimConstants.ShipRadius, Map.Width - SimConstants.ShipRadius);
            m.Y.ShouldBeInRange(SimConstants.ShipRadius, Map.Height - SimConstants.ShipRadius);
            foreach (var w in Map.Walls)
            {
                bool inside = m.X > w.MinX && m.X < w.MaxX && m.Y > w.MinY && m.Y < w.MaxY;
                inside.ShouldBeFalse($"tick {i}: {m} inside {w}");
            }
        }
    }
}
