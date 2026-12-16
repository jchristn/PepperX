// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;

namespace PepperX.Core.Scripting.Lua.Runtime;

internal readonly record struct LocalValueInfo
{
    public required ReadOnlyMemory<char> Name { get; init; }
    public required byte Index { get; init; }
    public required int StartPc { get; init; }
    public required int EndPc { get; init; }
}
