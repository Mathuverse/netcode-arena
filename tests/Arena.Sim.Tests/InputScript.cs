namespace Arena.Sim.Tests;

/// <summary>Deterministic pseudo-random inputs: held directions, sweeping aim, bursts of fire.</summary>
public sealed class InputScript(ulong seed, bool analog = false)
{
    private Rng _rng = new(seed);
    private int _hold;
    private sbyte _mx;
    private sbyte _my;
    private bool _fire;
    private uint _seq;

    public InputCmd Next(uint viewTick = 0)
    {
        if (_hold-- <= 0)
        {
            _hold = 3 + _rng.Next(40);
            if (analog)
            {
                _mx = (sbyte)(_rng.Next(255) - 127);
                _my = (sbyte)(_rng.Next(255) - 127);
            }
            else
            {
                _mx = (sbyte)((_rng.Next(3) - 1) * 127);
                _my = (sbyte)((_rng.Next(3) - 1) * 127);
            }

            _fire = _rng.Next(3) == 0;
        }

        short ax = (short)(_rng.Next(2001) - 1000);
        short ay = (short)(_rng.Next(2001) - 1000);
        return new InputCmd(++_seq, _mx, _my, ax, ay, _fire ? Buttons.Fire : Buttons.None, viewTick);
    }
}
