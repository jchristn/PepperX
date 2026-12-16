// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;

namespace PepperX.Core.Scripting.Lua;

/// <summary>The numeric text representation used by Lua execution.</summary>
internal enum LuaNumberFormat
{
    /// <summary>Invariant .NET formatting. This is the default.</summary>
    DotNet,

    /// <summary>Lua 5.2's default C-locale 14 significant digits and portable signed inf/nan spellings.</summary>
    Lua,
}
