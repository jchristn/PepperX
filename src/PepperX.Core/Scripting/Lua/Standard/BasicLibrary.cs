// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using System.Runtime.CompilerServices;
using PepperX.Core.Scripting.Lua.CodeAnalysis.Compilation;
using PepperX.Core.Scripting.Lua.Internal;
using PepperX.Core.Scripting.Lua.Internal.CompilerServices;
using PepperX.Core.Scripting.Lua.IO;
using PepperX.Core.Scripting.Lua.Runtime;
using PepperX.Core.Scripting.Lua.Standard.Internal;

// ReSharper disable MethodHasAsyncOverloadWithCancellation

namespace PepperX.Core.Scripting.Lua.Standard;

internal sealed class BasicLibrary
{
    public static readonly BasicLibrary Instance = new();

    static readonly HashSet<string> KnownCollectGarbageOptions = new(StringComparer.Ordinal)
    {
        "collect",
        "stop",
        "restart",
        "count",
        "step",
        "setpause",
        "setstepmul",
    };

    public BasicLibrary()
    {
        Functions =
        [
            new("assert", Assert),
            new("collectgarbage", CollectGarbage),
            new("error", Error),
            new("gcinfo", GarbageInfo),
            new("getmetatable", GetMetatable),
            new("ipairs", IPairs),
            new("load", Load),
            new("loadstring", LoadString),
            new("next", Next),
            new("pairs", Pairs),
            new("pcall", PCall),
            new("rawequal", RawEqual),
            new("rawget", RawGet),
            new("rawset", RawSet),
            new("select", Select),
            new("setmetatable", SetMetatable),
            new("tonumber", ToNumber),
            new("tostring", ToString),
            new("type", Type),
            new("unpack", TableLibrary.Instance.Unpack),
            new("xpcall", XPCall),
        ];

        IPairsIterator = new(
            "iterator",
            (context, cancellationToken) =>
            {
                var table = context.GetArgument<LuaTable>(0);
                var i = Math.Truncate(context.GetArgument<double>(1));

                i++;
                if (table.TryGetValue(i, out var value))
                {
                    return new(context.Return(i, value));
                }
                else
                {
                    return new(context.Return(LuaValue.Nil));
                }
            }
        );

        PairsIterator = new("iterator", Next);
    }

    public readonly LuaFunction[] Functions;
    readonly LuaFunction IPairsIterator;
    readonly LuaFunction PairsIterator;

    public ValueTask<int> Assert(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var arg0 = context.GetArgument(0);

        if (!arg0.ToBoolean())
        {
            var message = "assertion failed!";
            if (context.HasArgument(1))
            {
                // The message ends at a NUL byte, as it does in Redis.
                message = context.GetStringArgument(1);
                var end = message.IndexOf('\0');
                if (end >= 0)
                    message = message[..end];
            }

            throw new LuaAssertionException(context.State, message);
        }

        return new(context.Return(context.Arguments));
    }

    public ValueTask<int> CollectGarbage(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var option = context.HasArgument(0) ? context.GetStringArgument(0) : "collect";
        if (!KnownCollectGarbageOptions.Contains(option))
            context.ThrowBadArgument(1, $"invalid option '{option}'");

        // A script must not be able to start a collection of the whole process.
        return new(
            context.Return(
                option switch
                {
                    "count" => context.State.Budget.UsedBytes / 1024d,
                    "step" => false,
                    _ => 0,
                }
            )
        );
    }

    public ValueTask<int> GarbageInfo(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        return new(context.Return(Math.Floor(context.State.Budget.UsedBytes / 1024d)));
    }

    public ValueTask<int> Error(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var value = context.ArgumentCount == 0 ? LuaValue.Nil : context.Arguments[0];
        var level = context.HasArgument(1) ? context.GetIntegerArgument(1) : 1;
        if (level > 0 && value.Type == LuaValueType.Number)
            value = value.ToLuaString(context.State.Platform.NumberFormat);

        throw new LuaRuntimeException(context.State, value, level);
    }

    public ValueTask<int> GetMetatable(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var arg0 = context.GetArgument(0);

        if (context.GlobalState.TryGetMetatable(arg0, out var metatable))
        {
            if (metatable.TryGetValue(Metamethods.Metatable, out var metaMetatable))
            {
                return new(context.Return(metaMetatable));
            }
            else
            {
                return new(context.Return(metatable));
            }
        }
        else
        {
            return new(context.Return(LuaValue.Nil));
        }
    }

    public ValueTask<int> IPairs(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        return new(context.Return(IPairsIterator, context.GetTableArgument(0), 0));
    }

    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> Load(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var function = context.GetArgument<LuaFunction>(0);
        var name = ChunkName(context, context.HasArgument(1) ? context.GetStringArgument(1) : "=(load)");
        var previousHandler = context.State.ErrorHandlerIndex;
        context.State.ErrorHandlerIndex = 0;
        try
        {
            // Held, not only charged: nothing else refers to the text that the reader has given so far.
            using LuaTextBuilder source = new(context.State.Budget, 256);
            var stack = context.State.Stack;
            var top = stack.Count;
            context.State.NonYieldableCallCount++;
            try
            {
                while (true)
                {
                    var count = await context.State.RunCoreAsync(function, 0, top, cancellationToken);
                    var piece = count == 0 ? LuaValue.Nil : stack.Get(top);
                    stack.PopUntil(top);
                    if (piece.Type == LuaValueType.Nil)
                        break;
                    if (piece.Type is not (LuaValueType.String or LuaValueType.Number))
                        throw new LuaRuntimeException(context.State, "reader function must return a string");
                    var text = piece.ToLuaString(context.State.Platform.NumberFormat);
                    if (text.Length == 0)
                        break;
                    source.Append(text);
                }
            }
            finally
            {
                context.State.NonYieldableCallCount--;
            }
            return context.Return(context.State.LoadCore(source.AsSpan(), name));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ReturnLoadError(context, ex);
        }
        finally
        {
            context.State.ErrorHandlerIndex = previousHandler;
        }
    }

    public ValueTask<int> LoadString(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var source = context.GetStringArgument(0);
        var name = ChunkName(context, context.HasArgument(1) ? context.GetStringArgument(1) : source);
        try
        {
            return new(context.Return(context.State.LoadCore(source, name)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(ReturnLoadError(context, ex));
        }
    }

    // Lua reads the name as a C string. Cutting it once here saves looking for the NUL in every error message.
    static string ChunkName(LuaFunctionExecutionContext context, string name)
    {
        context.State.Budget.SpendLength(name.Length);
        var end = name.IndexOf('\0');
        if (end < 0)
            return name;
        context.State.Budget.ChargeString(end);
        return name[..end];
    }

    static int ReturnLoadError(LuaFunctionExecutionContext context, Exception ex)
    {
        context.State.Budget.ThrowIfFatal(ex);
        if (ex is not LuaRuntimeException luaException)
            return context.Return(LuaValue.Nil, context.State.Platform.GetErrorMessage(ex));
        var error =
            luaException.InnerException == null && luaException.ErrorObject.Type != LuaValueType.String
                ? luaException.ErrorObject
                : luaException.MinimalMessage(context.State.Platform);
        luaException.Forget();
        if (error.TryReadString(out var errorText))
            context.State.Budget.ChargeString(errorText.Length);
        return context.Return(LuaValue.Nil, error);
    }

    public ValueTask<int> Next(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var arg0 = context.GetArgument<LuaTable>(0);
        var arg1 = context.HasArgument(1) ? context.Arguments[1] : LuaValue.Nil;

        switch (arg0.TryGetNextStatus(arg1, out var kv))
        {
            case LuaNextStatus.Found:
                return new(context.Return(kv.Key, kv.Value));
            case LuaNextStatus.InvalidKey:
                // Lua 5.2 to 5.4 all reject a key that is not in the table, while a field cleared
                // during the traversal remains a valid cursor.
                throw new LuaRuntimeException(context.State, "invalid key to 'next'", 0);
            default:
                return new(context.Return(LuaValue.Nil));
        }
    }

    public ValueTask<int> Pairs(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        return new(context.Return(PairsIterator, context.GetTableArgument(0), LuaValue.Nil));
    }

    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> PCall(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        // Redis's pcall puts its result flag first, so without a function it calls the flag.
        if (context.ArgumentCount == 0)
            return context.Return(false, "attempt to call a boolean value");
        var frameCount = context.State.CallStackFrameCount;
        var previousHandler = context.State.ErrorHandlerIndex;
        context.State.ErrorHandlerIndex = 0;
        try
        {
            var count = await LuaVirtualMachine.Call(
                context.State,
                context.FrameBase,
                context.ReturnFrameBase + 1,
                cancellationToken
            );

            context.State.Stack.Get(context.ReturnFrameBase) = true;
            return count + 1;
        }
        catch (Exception ex)
        {
            context.State.Budget.ThrowIfFatal(ex);
            context.State.PopCallStackFrameUntil(frameCount);
            switch (ex)
            {
                case LuaCanceledException:
                    throw;
                case OperationCanceledException:
                    throw new LuaCanceledException(context.State, cancellationToken, ex);
                case LuaRuntimeException luaEx:
                {
                    LuaValue error =
                        luaEx.InnerException == null
                        && luaEx.ErrorObject.Type != LuaValueType.String
                            ? luaEx.ErrorObject
                            : luaEx.MinimalMessage(context.State.Platform);
                    luaEx.Forget();
                    if (error.TryReadString(out var errorText))
                        context.State.Budget.ChargeString(errorText.Length);
                    // Redis's pcall returns the text of an error table, or the table and what it has as text.
                    if (!error.TryRead<LuaTable>(out var errorTable))
                        return context.Return(false, error);
                    if (!errorTable.TryGetValue("err", out var err))
                        err = await LuaVirtualMachine.ExecuteGetTableSlowPath(
                            context.State,
                            error,
                            "err",
                            cancellationToken,
                            true
                        );
                    return err.Type is LuaValueType.String or LuaValueType.Number
                        ? context.Return(false, err)
                        : context.Return(false, error, err);
                }
                default:
                    return context.Return(false, context.State.Platform.GetErrorMessage(ex));
            }
        }
        finally
        {
            context.State.ErrorHandlerIndex = previousHandler;
        }
    }

    public ValueTask<int> RawEqual(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var arg0 = context.GetArgument(0);
        var arg1 = context.GetArgument(1);

        if (arg0.TryReadString(out var text) && arg1.TryReadString(out var other) && text.Length == other.Length)
            context.State.Budget.SpendLength(text.Length);
        return new(context.Return(arg0 == arg1));
    }

    public ValueTask<int> RawGet(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var arg0 = context.GetArgument<LuaTable>(0);
        var arg1 = context.GetArgument(1);
        arg0.TryGetValue(arg1, out var value);
        return new(context.Return(value));
    }

    public ValueTask<int> RawSet(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var arg0 = context.GetArgument<LuaTable>(0);
        var arg1 = context.GetArgument(1);
        var arg2 = context.GetArgument(2);

        arg0[arg1] = arg2;
        return new(context.Return(arg0));
    }

    public ValueTask<int> Select(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var selector = context.ArgumentCount > 0 ? context.Arguments[0] : LuaValue.Nil;
        if (selector.Type == LuaValueType.String)
        {
            var text = selector.UnsafeReadString();
            if (text.Length > 0 && text[0] == '#')
                return new(context.Return(context.ArgumentCount - 1));
        }

        var index = context.GetIntegerArgument(0);
        if (index < 0)
            index += context.ArgumentCount;
        else if (index > context.ArgumentCount)
            index = context.ArgumentCount;
        if (index < 1)
            context.ThrowBadArgument(1, "index out of range");
        return new(context.Return(context.Arguments[index..]));
    }

    public ValueTask<int> SetMetatable(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var arg0 = context.GetArgument<LuaTable>(0);
        var arg1 = context.GetArgumentOrDefault(1);

        if (arg1.Type is not (LuaValueType.Nil or LuaValueType.Table) || context.ArgumentCount < 2)
            context.ThrowBadArgument(2, "nil or table expected");

        if (arg0.Metatable != null && arg0.Metatable.TryGetValue(Metamethods.Metatable, out _))
        {
            throw new LuaRuntimeException(context.State, "cannot change a protected metatable");
        }
        else if (arg1.Type is LuaValueType.Nil)
        {
            arg0.Metatable = null;
        }
        else
        {
            arg0.Metatable = arg1.Read<LuaTable>();
        }

        return new(context.Return(arg0));
    }

    public ValueTask<int> ToNumber(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var value = context.GetArgument(0);
        context.State.Budget.Spend(value.TextLength >> 2);
        if (!context.HasArgument(1))
        {
            if (value.Type == LuaValueType.Number)
                return new(context.Return(value));
            return new(
                context.Return(
                    value.TryReadDouble(out var number)
                        ? new LuaValue(number)
                        : LuaValue.Nil
                )
            );
        }

        var radix = context.GetIntegerArgument(1);
        if (radix == 10)
            return new(context.Return(value.TryReadDouble(out var plain) ? plain : LuaValue.Nil));
        var text = context.GetStringArgument(0);
        if (radix is < 2 or > 36)
            context.ThrowBadArgument(2, "base out of range");
        return new(context.Return(LuaNumber.TryParse(text, radix, out var parsed) ? parsed : LuaValue.Nil));
    }

    public ValueTask<int> ToString(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var arg0 = context.GetArgument(0);
        context.Return();
        return arg0.CallToStringAsync(context, cancellationToken);
    }

    public ValueTask<int> Type(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var arg0 = context.GetArgument(0);

        return new(
            context.Return(
                arg0.Type switch
                {
                    LuaValueType.Nil => "nil",
                    LuaValueType.Boolean => "boolean",
                    LuaValueType.String => "string",
                    LuaValueType.Number => "number",
                    LuaValueType.Function => "function",
                    LuaValueType.Thread => "thread",
                    LuaValueType.LightUserData => "userdata",
                    LuaValueType.UserData => "userdata",
                    LuaValueType.Table => "table",
                    _ => throw new NotImplementedException(),
                }
            )
        );
    }

    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> XPCall(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var state = context.State;
        var frameCount = state.CallStackFrameCount;
        context.RequireArgument(1);
        var arg0 = context.GetArgument(0);
        var arg1 = context.GetArgument(1);
        var previousHandler = state.ErrorHandlerIndex;
        // Lua 5.1 passes no arguments to the function. The frame base moves with the top, so read it first.
        var frameBase = context.FrameBase;
        state.Stack.SetTop(frameBase + 2);
        var functionBase = state.Stack.Count - 1;
        // Keep the handler below the forwarded arguments and the result range.
        var handlerIndex = Math.Min(context.ReturnFrameBase, frameBase);
        state.Stack.Get(handlerIndex) = arg1;
        state.ErrorHandlerIndex = handlerIndex + 1;

        try
        {
            var stack = context.State.Stack;
            stack.Get(functionBase) = arg0;
            var count = await LuaVirtualMachine.Call(
                context.State,
                functionBase,
                context.ReturnFrameBase + 1,
                cancellationToken
            );

            stack.Get(context.ReturnFrameBase) = true;
            return count + 1;
        }
        catch (Exception ex)
            when (state.ErrorHandlerIndex != 0 && ex is not OperationCanceledException)
        {
            state.Budget.ThrowIfFatal(ex);
            ex = await state.HandleErrorAsync(ex, cancellationToken);
            return FinishXPCall(context, ex, frameCount, handlerIndex, cancellationToken);
        }
        catch (Exception ex)
        {
            return FinishXPCall(context, ex, frameCount, handlerIndex, cancellationToken);
        }
        finally
        {
            state.ErrorHandlerIndex = previousHandler;
        }
    }

    static int FinishXPCall(
        LuaFunctionExecutionContext context,
        Exception exception,
        int frameCount,
        int handlerIndex,
        CancellationToken cancellationToken
    )
    {
        context.State.Budget.ThrowIfFatal(exception);
        context.State.PopCallStackFrameUntil(frameCount);
        if (exception is LuaCanceledException)
            throw exception;
        if (exception is OperationCanceledException)
            throw new LuaCanceledException(context.State, cancellationToken, exception);
        if (exception is LuaRuntimeException luaException)
            luaException.Forget();
        return context.Return(false, context.State.Stack.Get(handlerIndex));
    }
}
