// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Diagnostics;
using PepperX.Core.Scripting.Lua.Runtime;

namespace PepperX.Core.Scripting.Lua.Standard;

internal static class OpenLibsExtensions
{
    public static void OpenBasicLibrary(this LuaState state)
    {
        var globalState = state.GlobalState;
        globalState.Environment["_G"] = globalState.Environment;
        globalState.Environment["_VERSION"] = "Lua 5.1";
        foreach (var func in BasicLibrary.Instance.Functions)
        {
            globalState.Environment[func.Name] = func;
        }
    }

    public static void OpenCoroutineLibrary(this LuaState state)
    {
        var globalState = state.GlobalState;
        LuaTable coroutine = new(0, CoroutineLibrary.Instance.Functions.Length, globalState.Budget);
        foreach (var func in CoroutineLibrary.Instance.Functions)
        {
            coroutine[func.Name] = func.Func;
        }

        globalState.Environment["coroutine"] = coroutine;
    }

    public static void OpenMathLibrary(this LuaState state)
    {
        var globalState = state.GlobalState;
        LuaTable math = new(0, MathematicsLibrary.Instance.Functions.Length, globalState.Budget);
        foreach (var func in MathematicsLibrary.Instance.Functions)
        {
            math[func.Name] = func.Func;
        }

        math["pi"] = Math.PI;
        math["huge"] = double.PositiveInfinity;

        globalState.Environment["math"] = math;
    }

    public static void OpenStringLibrary(this LuaState state)
    {
        var globalState = state.GlobalState;
        LuaTable @string = new(0, StringLibrary.Instance.Functions.Length, globalState.Budget);
        foreach (var func in StringLibrary.Instance.Functions)
        {
            @string[func.Name] = func.Func;
        }

        globalState.Environment["string"] = @string;

        // set __index
        LuaValue key = new("");
        if (!globalState.TryGetMetatable(key, out var metatable))
        {
            metatable = new();
            globalState.SetMetatable(key, metatable);
        }

        metatable[Metamethods.Index] = @string;
    }

    public static void OpenTableLibrary(this LuaState state)
    {
        var globalState = state.GlobalState;
        LuaTable table = new(0, TableLibrary.Instance.Functions.Length, globalState.Budget);
        foreach (var func in TableLibrary.Instance.Functions)
        {
            table[func.Name] = func.Func;
        }

        globalState.Environment["table"] = table;
    }

    /// <summary>The library <c>os</c> with only <c>clock</c>, as Redis gives to scripts.</summary>
    public static void OpenClockLibrary(this LuaState state)
    {
        var globalState = state.GlobalState;
        LuaTable os = new(0, 1, globalState.Budget);
        os["clock"] = new LuaFunction(
            "clock",
            static (context, _) =>
                new(context.Return(Stopwatch.GetElapsedTime(startTime).TotalSeconds))
        );
        globalState.Environment["os"] = os;
    }

    // Wall time, not processor time: the processor time of the server would show the load of others.
    static readonly long startTime = Stopwatch.GetTimestamp();

    public static void OpenStandardLibraries(this LuaState state)
    {
        state.OpenBasicLibrary();
        state.OpenCoroutineLibrary();
        state.OpenMathLibrary();
        state.OpenStringLibrary();
        state.OpenTableLibrary();
        state.OpenClockLibrary();
    }
}
