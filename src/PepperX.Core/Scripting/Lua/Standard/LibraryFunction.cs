// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Threading;
using System.Threading.Tasks;

namespace PepperX.Core.Scripting.Lua.Standard;

internal readonly record struct LibraryFunction(string Name, LuaFunction Func)
{
    public LibraryFunction(
        string libraryName,
        string name,
        Func<LuaFunctionExecutionContext, CancellationToken, ValueTask<int>> function
    )
        : this(name, new(libraryName + "." + name, function)) { }
}
