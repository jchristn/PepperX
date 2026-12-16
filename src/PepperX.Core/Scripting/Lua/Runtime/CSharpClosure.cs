// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Threading;
using System.Threading.Tasks;

namespace PepperX.Core.Scripting.Lua.Runtime;

internal sealed class CSharpClosure(
    string name,
    LuaValue[] upValues,
    Func<LuaFunctionExecutionContext, CancellationToken, ValueTask<int>> func
) : LuaFunction(name, func)
{
    public readonly LuaValue[] UpValues = upValues;
}
