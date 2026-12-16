// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;

namespace PepperX.Core.Scripting.Lua;

internal enum LuaThreadStatus : byte
{
    Suspended,
    Normal,
    Running,
    Dead,
}
