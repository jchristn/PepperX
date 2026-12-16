// Part of PepperX, not of Lua-CSharp.
namespace PepperX.Core.Scripting.Lua.Standard.Internal;

/// <summary>
/// The POSIX lrand48 generator, which gives the same math.random sequence as Redis for the same seed.
/// </summary>
sealed class LuaRandom
{
    ulong state;

    public LuaRandom(int seed) => Seed(seed);

    public void Seed(int seed) => state = ((ulong)(uint)seed << 16) | 0x330E;

    /// <summary>A number from 0 up to, but not including, 1.</summary>
    public double NextDouble()
    {
        state = ((0x5DEECE66D * state) + 0xB) & ((1UL << 48) - 1);
        return (state >> 17) % int.MaxValue / (double)int.MaxValue;
    }
}
