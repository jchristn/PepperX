// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using PepperX.Core.Scripting.Lua.Runtime;

namespace PepperX.Core.Scripting.Lua;

internal readonly struct LuaStackReader : IDisposable
{
    readonly LuaStack stack;
    readonly int returnBase;

    internal LuaStackReader(LuaStack stack, int returnBase)
    {
        this.stack = stack;
        this.returnBase = returnBase;
    }

    public int Count => stack.Count - returnBase;

    public int Length => stack.Count - returnBase;

    public ReadOnlySpan<LuaValue> AsSpan()
    {
        return stack.AsSpan()[returnBase..];
    }

    public LuaValue this[int index] => AsSpan()[index];

    public void Dispose()
    {
        stack.PopUntil(returnBase);
    }
}
