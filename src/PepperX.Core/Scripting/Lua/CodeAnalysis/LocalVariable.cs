// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;

namespace PepperX.Core.Scripting.Lua.CodeAnalysis;

internal record struct LocalVariable
{
    public string Name;
    public int StartPc,
        EndPc;
}
