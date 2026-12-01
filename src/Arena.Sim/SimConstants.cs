namespace Arena.Sim;

/// <summary>
/// Every tuning number of the simulation. The movement constants are duplicated in
/// web/src/sim/constants.ts; the golden-vector fixture records them so a drift fails the TS test.
/// </summary>
public static class SimConstants
{
    public const int TickRate = 30;
    public const double Dt = 1.0 / TickRate;

    // Movement (predicted on the client: keep in sync with web/src/sim/constants.ts)
    public const double ShipRadius = 14.0;
    public const double AccelPerTick = 90.0;        // u/s added per tick at full stick
    public const double Friction = 0.86;            // velocity multiplier per tick
    public const double MaxSpeed = 280.0;           // u/s
    public const double MaxSpeedBoost = 390.0;      // u/s with the speed pickup
    public const double StopSpeed = 0.5;            // below this with no input the ship stops
    public const double Quantum = 16.0;             // positions and velocities live on a 1/16 grid
    public const int StickMax = 127;

    // Combat (server only)
    public const int MaxHp = 100;
    public const int ShotDamage = 25;
    public const int FireCooldownTicks = 8;         // 3.75 shots/s
    public const double ShotRange = 900.0;
    public const int RespawnTicks = 60;             // 2 s
    public const int SpawnProtectionTicks = 45;     // 1.5 s
    // Lag compensation: up to 200 ms of network delay plus the client's fixed 100 ms interpolation
    // delay, which the server knows exactly (docs/adr/0004). 9 ticks = 300 ms.
    public const int MaxRewindTicks = 9;
    public const int HistoryTicks = 12;

    // Pickups
    public const double PickupRadius = 16.0;
    public const int ShieldAmount = 50;
    public const int BoostTicks = 180;              // 6 s
    public const int PickupRespawnTicks = 450;      // 15 s

    // Rounds
    public const int RoundTicks = 3 * 60 * TickRate;   // 3 minutes
    public const int IntermissionTicks = 8 * TickRate; // 8 s scoreboard
}
