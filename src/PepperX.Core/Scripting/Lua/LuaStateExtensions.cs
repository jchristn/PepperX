// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
using PepperX.Core.Scripting.Lua.Internal;
using PepperX.Core.Scripting.Lua.Internal.CompilerServices;
using PepperX.Core.Scripting.Lua.Runtime;

// ReSharper disable MethodHasAsyncOverloadWithCancellation

namespace PepperX.Core.Scripting.Lua;

internal static class LuaStateExtensions
{
    /// <summary>Executes .NET source text with an optional .NET chunk name.</summary>
    public static ValueTask<int> DoStringAsync(
        this LuaState state,
        string source,
        Memory<LuaValue> results,
        string? chunkName = null,
        CancellationToken cancellationToken = default
    )
    {
        var closure = state.Load(source, chunkName ?? source);
        return ExecuteAsync(state, closure, results, cancellationToken);
    }

    /// <summary>Executes .NET source text with an optional .NET chunk name.</summary>
    public static ValueTask<LuaValue[]> DoStringAsync(
        this LuaState state,
        string source,
        string? chunkName = null,
        CancellationToken cancellationToken = default
    )
    {
        var closure = state.Load(source, chunkName ?? source);
        return ExecuteAsync(state, closure, cancellationToken);
    }

    public static ValueTask<int> ExecuteAsync(
        this LuaState state,
        ReadOnlySpan<byte> source,
        Memory<LuaValue> results,
        string chunkName,
        CancellationToken cancellationToken = default
    )
    {
        var closure = state.Load(source, chunkName);
        return ExecuteAsync(state, closure, results, cancellationToken);
    }

    public static ValueTask<LuaValue[]> ExecuteAsync(
        this LuaState state,
        ReadOnlySpan<byte> source,
        string chunkName,
        CancellationToken cancellationToken = default
    )
    {
        var closure = state.Load(source, chunkName);
        return ExecuteAsync(state, closure, cancellationToken);
    }

    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    public static async ValueTask<int> ExecuteAsync(
        this LuaState state,
        LuaClosure closure,
        Memory<LuaValue> buffer,
        CancellationToken cancellationToken = default
    )
    {
        var count = await state.RunAsync(closure, 0, cancellationToken);
        using var results = state.ReadStack(count);
        results.AsSpan()[..Math.Min(buffer.Length, results.Length)].CopyTo(buffer.Span);
        return results.Count;
    }

    public static ValueTask<LuaValue[]> ExecuteAsync(
        this LuaState state,
        LuaClosure closure,
        CancellationToken cancellationToken = default
    ) => ExecuteAsync(state, closure, 0, cancellationToken);

    /// <summary>Calls a function with the arguments on top of the stack.</summary>
    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    public static async ValueTask<LuaValue[]> ExecuteAsync(
        this LuaState state,
        LuaFunction function,
        int argumentCount,
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            var count = await state.RunAsync(function, argumentCount, cancellationToken);
            using var results = state.ReadStack(count);
            return results.AsSpan().ToArray();
        }
        finally
        {
            // The caller would otherwise continue on top of the calls that were unwound.
            if (state.Budget.Unwound)
                await System.Threading.Tasks.Task.CompletedTask.ConfigureAwait(
                    ConfigureAwaitOptions.ForceYielding
                );
        }
    }

    public static void Push(this LuaState state, LuaValue value)
    {
        state.Stack.Push(value);
    }

    public static void Push(this LuaState state, params ReadOnlySpan<LuaValue> span)
    {
        state.Stack.PushRange(span);
    }

    public static void Pop(this LuaState state, int count)
    {
        state.Stack.Pop(count);
    }

    public static LuaValue Pop(this LuaState state)
    {
        return state.Stack.Pop();
    }

    public static LuaStackReader ReadStack(this LuaState state, int argumentCount)
    {
        var stack = state.Stack;
        return new(stack, stack.Count - argumentCount);
    }

    public static ValueTask<LuaValue> AddAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken = default
    )
    {
        if (x.TryReadDouble(out var numX) && y.TryReadDouble(out var numY))
        {
            return new(numX + numY);
        }

        return LuaVirtualMachine.ExecuteBinaryOperationMetaMethod(
            state,
            x,
            y,
            OpCode.Add,
            cancellationToken
        );
    }

    public static ValueTask<LuaValue> SubAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken = default
    )
    {
        if (x.TryReadDouble(out var numX) && y.TryReadDouble(out var numY))
        {
            return new(numX - numY);
        }

        return LuaVirtualMachine.ExecuteBinaryOperationMetaMethod(
            state,
            x,
            y,
            OpCode.Sub,
            cancellationToken
        );
    }

    public static ValueTask<LuaValue> MulAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken = default
    )
    {
        if (x.TryReadDouble(out var numX) && y.TryReadDouble(out var numY))
        {
            return new(numX * numY);
        }

        return LuaVirtualMachine.ExecuteBinaryOperationMetaMethod(
            state,
            x,
            y,
            OpCode.Mul,
            cancellationToken
        );
    }

    public static ValueTask<LuaValue> DivAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken = default
    )
    {
        if (x.TryReadDouble(out var numX) && y.TryReadDouble(out var numY))
        {
            return new(numX / numY);
        }

        return LuaVirtualMachine.ExecuteBinaryOperationMetaMethod(
            state,
            x,
            y,
            OpCode.Div,
            cancellationToken
        );
    }

    public static ValueTask<LuaValue> ModAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken = default
    )
    {
        if (x.TryReadDouble(out var numX) && y.TryReadDouble(out var numY))
        {
            return new(LuaVirtualMachine.Mod(numX, numY));
        }

        return LuaVirtualMachine.ExecuteBinaryOperationMetaMethod(
            state,
            x,
            y,
            OpCode.Mod,
            cancellationToken
        );
    }

    public static ValueTask<LuaValue> PowAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken = default
    )
    {
        if (x.TryReadDouble(out var numX) && y.TryReadDouble(out var numY))
        {
            return new(LuaNumber.Pow(numX, numY));
        }

        return LuaVirtualMachine.ExecuteBinaryOperationMetaMethod(
            state,
            x,
            y,
            OpCode.Pow,
            cancellationToken
        );
    }

    public static ValueTask<LuaValue> UnmAsync(
        this LuaState state,
        LuaValue value,
        CancellationToken cancellationToken = default
    )
    {
        if (value.TryReadDouble(out var numB))
        {
            return new(-numB);
        }

        return LuaVirtualMachine.ExecuteUnaryOperationMetaMethod(
            state,
            value,
            OpCode.Unm,
            cancellationToken,
            isHostCall: true
        );
    }

    public static ValueTask<LuaValue> LenAsync(
        this LuaState state,
        LuaValue value,
        CancellationToken cancellationToken = default
    )
    {
        if (value.TryReadString(out var str))
        {
            return new(str.Length);
        }

        if (value.TryReadTable(out var table) && table.Metatable is null)
        {
            return new(table.ArrayLength);
        }

        return LuaVirtualMachine.ExecuteUnaryOperationMetaMethod(
            state,
            value,
            OpCode.Len,
            cancellationToken,
            isHostCall: true
        );
    }

    public static ValueTask<bool> LessThanAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken = default
    ) => LessThanCoreAsync(state, x, y, cancellationToken, isHostCall: true);

    internal static ValueTask<bool> LessThanCoreAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken,
        bool isHostCall = false
    )
    {
        if (x.TryReadNumber(out var numX) && y.TryReadNumber(out var numY))
        {
            return new(numX < numY);
        }

        if (x.TryReadString(out var strX) && y.TryReadString(out var strY))
        {
            var c = StringComparer.Ordinal.Compare(strX, strY);
            return new(c < 0);
        }

        return LuaVirtualMachine.ExecuteCompareOperationMetaMethod(
            state,
            x,
            y,
            OpCode.Lt,
            cancellationToken,
            isHostCall
        );
    }

    public static ValueTask<bool> LessThanOrEqualsAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken = default
    )
    {
        if (x.TryReadNumber(out var numX) && y.TryReadNumber(out var numY))
        {
            return new(numX <= numY);
        }

        if (x.TryReadString(out var strX) && y.TryReadString(out var strY))
        {
            var c = StringComparer.Ordinal.Compare(strX, strY);
            return new(c <= 0);
        }

        return LuaVirtualMachine.ExecuteCompareOperationMetaMethod(
            state,
            x,
            y,
            OpCode.Le,
            cancellationToken,
            isHostCall: true
        );
    }

    public static ValueTask<bool> EqualsAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken = default
    )
    {
        if (x == y)
        {
            return new(true);
        }

        return LuaVirtualMachine.ExecuteCompareOperationMetaMethod(
            state,
            x,
            y,
            OpCode.Eq,
            cancellationToken,
            isHostCall: true
        );
    }

    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    public static async ValueTask<LuaValue> GetTableAsync(
        this LuaState state,
        LuaValue table,
        LuaValue key,
        CancellationToken cancellationToken = default
    )
    {
        if (table.TryReadTable(out var luaTable))
        {
            if (luaTable.TryGetValue(key, out var value))
            {
                return value;
            }
        }

        return await LuaVirtualMachine.ExecuteGetTableSlowPath(
            state,
            table,
            key,
            cancellationToken,
            isHostCall: true
        );
    }

    public static ValueTask SetTableAsync(
        this LuaState state,
        LuaValue table,
        LuaValue key,
        LuaValue value,
        CancellationToken cancellationToken = default
    ) => SetTableCoreAsync(state, table, key, value, cancellationToken, isHostCall: true);

    internal static ValueTask SetTableCoreAsync(
        this LuaState state,
        LuaValue table,
        LuaValue key,
        LuaValue value,
        CancellationToken cancellationToken,
        bool isHostCall = false
    )
    {
        if (key.TryReadNumber(out var numB))
        {
            if (double.IsNaN(numB))
            {
                throw new LuaRuntimeException(state, "table index is NaN");
            }
        }

        if (table.TryReadTable(out var luaTable))
        {
            ref var valueRef = ref luaTable.FindValueForWrite(key);
            if (!Unsafe.IsNullRef(ref valueRef) && valueRef.Type != LuaValueType.Nil)
            {
                luaTable.SetExistingValue(key, ref valueRef, value);
                return default;
            }
        }

        return LuaVirtualMachine.ExecuteSetTableSlowPath(
            state,
            table,
            key,
            value,
            cancellationToken,
            isHostCall
        );
    }

    public static ValueTask<LuaValue> ConcatAsync(
        this LuaState state,
        ReadOnlySpan<LuaValue> values,
        CancellationToken cancellationToken = default
    )
    {
        state.Stack.PushRange(values);
        return ConcatAsync(state, values.Length, cancellationToken);
    }

    public static ValueTask<LuaValue> ConcatAsync(
        this LuaState state,
        int concatCount,
        CancellationToken cancellationToken = default
    )
    {
        return LuaVirtualMachine.Concat(state, concatCount, cancellationToken);
    }

    public static ValueTask<int> CallAsync(
        this LuaState state,
        int funcIndex,
        CancellationToken cancellationToken = default
    )
    {
        return state.CallAsync(funcIndex, funcIndex, cancellationToken);
    }

    public static ValueTask<int> CallAsync(
        this LuaState state,
        int funcIndex,
        int returnBase,
        CancellationToken cancellationToken = default
    )
    {
        if (state.ErrorHandlerIndex == 0)
            return LuaVirtualMachine.Call(state, funcIndex, returnBase, cancellationToken);
        return Impl(state, funcIndex, returnBase, cancellationToken);

        [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
        static async ValueTask<int> Impl(
            LuaState state,
            int funcIndex,
            int returnBase,
            CancellationToken cancellationToken
        )
        {
            // Host callers can catch the error before it propagates back into Lua.
            var previousHandler = state.ErrorHandlerIndex;
            state.ErrorHandlerIndex = 0;
            try
            {
                return await LuaVirtualMachine.Call(
                    state,
                    funcIndex,
                    returnBase,
                    cancellationToken
                );
            }
            finally
            {
                state.ErrorHandlerIndex = previousHandler;
            }
        }
    }

    public static ValueTask<LuaValue[]> CallAsync(
        this LuaState state,
        LuaValue function,
        ReadOnlySpan<LuaValue> arguments,
        CancellationToken cancellationToken = default
    )
    {
        var funcIndex = state.Stack.Count;
        state.Stack.PushRange(function, arguments);
        return Impl(state, funcIndex, cancellationToken);

        [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
        static async ValueTask<LuaValue[]> Impl(
            LuaState state,
            int funcIndex,
            CancellationToken cancellationToken
        )
        {
            var previousHandler = state.ErrorHandlerIndex;
            state.ErrorHandlerIndex = 0;
            try
            {
                await LuaVirtualMachine.Call(state, funcIndex, funcIndex, cancellationToken);
                return state.Stack.AsSpan()[funcIndex..].ToArray();
            }
            finally
            {
                state.ErrorHandlerIndex = previousHandler;
                state.Stack.PopUntil(funcIndex);
            }
        }
    }
}
