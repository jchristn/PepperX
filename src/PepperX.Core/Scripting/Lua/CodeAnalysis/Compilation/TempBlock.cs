// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;

namespace PepperX.Core.Scripting.Lua.CodeAnalysis.Compilation;

readonly ref struct TempBlock(LuaState state)
{
    public void Dispose()
    {
        state.CallCount--;
    }
}
