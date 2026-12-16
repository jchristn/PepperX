// Added for PepperX. See README.md in Scripting/Lua.
using System;
using System.Threading;

namespace PepperX.Core.Scripting.Lua.Runtime;

/// <summary>Memory that the scripts of one process share. Thread-safe.</summary>
internal sealed class LuaMemoryPool(long capacity)
{
    long reserved;

    public long Capacity { get; } = capacity;

    public long ReservedBytes => Interlocked.Read(ref reserved);

    /// <summary>Reserves memory, or returns false and changes nothing when not enough is left.</summary>
    public bool TryReserve(long bytes)
    {
        var current = Interlocked.Read(ref reserved);
        while (true)
        {
            if (bytes > Capacity - current)
                return false;
            var seen = Interlocked.CompareExchange(ref reserved, current + bytes, current);
            if (seen == current)
                return true;
            current = seen;
        }
    }

    public void Release(long bytes) => Interlocked.Add(ref reserved, -bytes);
}
