namespace Arena.Sim;

[Flags]
public enum Buttons : byte
{
    None = 0,
    Fire = 1,
}

/// <summary>
/// One tick of player intent. The client never sends a position: only these values.
/// Move is a stick in [-127, 127] per axis (keys give ±127). Aim is a direction vector of
/// any length, so the simulation needs no trigonometry and replays bit for bit in JavaScript.
/// ViewTick + ViewFrac/256 is the server time the player was looking at when they fired
/// (used by lag compensation).
/// </summary>
public readonly record struct InputCmd(
    uint Seq,
    sbyte MoveX,
    sbyte MoveY,
    short AimX,
    short AimY,
    Buttons Buttons,
    uint ViewTick = 0,
    byte ViewFrac = 0)
{
    public bool Fire => (Buttons & Buttons.Fire) != 0;

    /// <summary>What the server repeats when an input is late: keep moving, never fire.</summary>
    public InputCmd AsRepeat() => this with { Buttons = Buttons & ~Buttons.Fire };
}
