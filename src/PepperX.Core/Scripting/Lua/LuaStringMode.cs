// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;

namespace PepperX.Core.Scripting.Lua;

/// <summary>The string representation used by a Lua state and its streams.</summary>
internal enum LuaStringMode
{
    /// <summary>Strings contain UTF-16 code units. This is the default.</summary>
    Utf16,

    /// <summary>Each char holds one byte, including arbitrary binary data.</summary>
    Bytes,
}
