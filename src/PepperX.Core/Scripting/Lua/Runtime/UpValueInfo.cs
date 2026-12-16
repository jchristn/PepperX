// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;

namespace PepperX.Core.Scripting.Lua.Runtime;

internal readonly record struct UpValueInfo
{
    public required ReadOnlyMemory<char> Name { get; init; }
    public required int Index { get; init; }
    public required int Id { get; init; }
    public required bool IsInRegister { get; init; }
}
