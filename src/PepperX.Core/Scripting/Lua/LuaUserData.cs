// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;

namespace PepperX.Core.Scripting.Lua;

sealed class LuaUserData : ILuaUserData
{
    public LuaTable? Metatable { get; set; }
    readonly LuaValue[] userValues = new LuaValue[1];

    public Span<LuaValue> UserValues => userValues;

    public LuaUserData(LuaValue value, LuaTable? metatable)
    {
        userValues[0] = value;
        Metatable = metatable;
    }
}

internal interface ILuaUserData
{
    LuaTable? Metatable { get; set; }

    // We use span for compatibility with lua5.4.
    Span<LuaValue> UserValues => default;
}
