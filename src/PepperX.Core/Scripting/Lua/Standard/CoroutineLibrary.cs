// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Threading;
using System.Threading.Tasks;
using PepperX.Core.Scripting.Lua.Runtime;

namespace PepperX.Core.Scripting.Lua.Standard;

internal sealed class CoroutineLibrary
{
    public static readonly CoroutineLibrary Instance = new();

    public CoroutineLibrary()
    {
        var libraryName = "coroutine";
        Functions =
        [
            new(libraryName, "create", Create),
            new(libraryName, "resume", Resume),
            new(libraryName, "running", Running),
            new(libraryName, "status", Status),
            new(libraryName, "wrap", Wrap),
            new(libraryName, "yield", Yield),
        ];
    }

    public readonly LibraryFunction[] Functions;

    static LuaFunction GetLuaFunction(LuaFunctionExecutionContext context)
    {
        if (context.HasArgument(0) && context.Arguments[0].TryRead<LuaClosure>(out var function))
            return function;
        LuaRuntimeException.BadArgument(context.State, 1, "Lua function expected");
        return null!;
    }

    static LuaState GetCoroutine(LuaFunctionExecutionContext context)
    {
        if (context.HasArgument(0) && context.Arguments[0].TryRead<LuaState>(out var state))
            return state;
        LuaRuntimeException.BadArgument(context.State, 1, "coroutine expected");
        return null!;
    }

    public ValueTask<int> Create(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var arg0 = GetLuaFunction(context);
        return new(context.Return(context.State.CreateCoroutine(arg0, true)));
    }

    public ValueTask<int> Resume(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var state = GetCoroutine(context);
        return state.ResumeAsync(
            context with
            {
                ArgumentCount = context.ArgumentCount - 1,
            },
            cancellationToken
        );
    }

    public ValueTask<int> Running(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        return new(
            context.State == context.GlobalState.MainThread
                ? context.Return(LuaValue.Nil)
                : context.Return(context.State)
        );
    }

    public ValueTask<int> Status(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var state = GetCoroutine(context);
        return new(
            context.Return(
                state.GetStatus() switch
                {
                    LuaThreadStatus.Normal => "normal",
                    LuaThreadStatus.Suspended => "suspended",
                    LuaThreadStatus.Running => "running",
                    LuaThreadStatus.Dead => "dead",
                    _ => "",
                }
            )
        );
    }

    public ValueTask<int> Wrap(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var arg0 = GetLuaFunction(context);
        context.State.Budget.Charge(LuaHeapTracer.NativeClosureSize + 24);
        var state = context.State.CreateCoroutine(arg0, false);
        return new(context.Return(new CSharpClosure("wrap", [state], WrapResume)));
    }

    static ValueTask<int> WrapResume(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var state = context.GetCsClosure()!.UpValues[0].Read<LuaState>();
        return state.ResumeWrappedAsync(context, cancellationToken);
    }

    public ValueTask<int> Yield(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        return context.State.YieldAsync(context, cancellationToken);
    }
}
