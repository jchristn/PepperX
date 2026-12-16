// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
using PepperX.Core.Scripting.Lua.Internal;
using PepperX.Core.Scripting.Lua.Internal.CompilerServices;
using PepperX.Core.Scripting.Lua.Runtime;
using PepperX.Core.Scripting.Lua.Standard.Internal;

namespace PepperX.Core.Scripting.Lua.Standard;

internal sealed class TableLibrary
{
    public static readonly TableLibrary Instance = new();

    public TableLibrary()
    {
        var libraryName = "table";
        Functions =
        [
            new(libraryName, "concat", Concat),
            new(libraryName, "foreach", ForEach),
            new(libraryName, "foreachi", ForEachInteger),
            new(libraryName, "getn", GetLength),
            new(libraryName, "insert", Insert),
            new(libraryName, "maxn", MaxNumber),
            new(libraryName, "remove", Remove),
            new(libraryName, "setn", SetLength),
            new(libraryName, "sort", Sort),
        ];
    }

    public readonly LibraryFunction[] Functions;

    const int MaxResults = 8000;

    public ValueTask<int> Concat(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var arg0 = context.GetArgument<LuaTable>(0);
        var arg1 = context.HasArgument(1) ? context.GetStringArgument(1) : "";
        var arg2 = (long)context.GetIntegerArgument(2, 1);
        var arg3 = context.HasArgument(3) ? context.GetIntegerArgument(3) : arg0.ArrayLength;

        if (arg2 > arg3)
            return new(context.Return(""));

        using LuaTextBuilder builder = new(context.State.Budget, 64);
        Span<char> numberBuffer = stackalloc char[32];

        for (var i = arg2; ; i++)
        {
            context.State.Budget.Spend(1);
            var value = arg0[i];
            if (value.Type is LuaValueType.String)
            {
                builder.Append(value.UnsafeReadString());
            }
            else if (value.Type is LuaValueType.Number)
            {
                var number = value.UnsafeReadDouble();
                if (
                    NumberFormatter.TryFormat(
                        number,
                        numberBuffer,
                        out var written,
                        context.State.Platform.NumberFormat
                    )
                )
                {
                    builder.Append(numberBuffer[..written]);
                }
                else
                {
                    builder.Append(value.ToLuaString(context.State.Platform.NumberFormat));
                }
            }
            else
            {
                throw new LuaRuntimeException(
                    context.State,
                    $"invalid value ({LuaValue.ToString(value.Type)}) at index {i} in table for 'concat'"
                );
            }

            if (i == arg3)
                break;
            builder.Append(arg1);
        }

        return new(context.Return(builder.Build()));
    }

    public ValueTask<int> Insert(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var table = context.GetTableArgument(0);
        var end = table.ArrayLength + 1L;
        long index;
        switch (context.ArgumentCount)
        {
            case 2:
                index = end;
                break;
            case 3:
                index = context.GetIntegerArgument(1);
                break;
            default:
                throw new LuaRuntimeException(context.State, "wrong number of arguments to 'insert'");
        }

        var value = context.Arguments[^1];
        if (index >= 1 && index <= end && table.TryInsertWithinArray((int)index, (int)(end - 1), value))
            return new(context.Return());
        // Any position is valid. The elements from it up to the end move one place.
        for (var i = end; i > index; i--)
        {
            context.State.Budget.Spend(1);
            table[i] = table[i - 1];
        }
        table[index] = value;
        return new(context.Return());
    }

    public ValueTask<int> GetLength(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        return new(context.Return(context.GetTableArgument(0).ArrayLength));
    }

    public ValueTask<int> SetLength(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        context.GetTableArgument(0);
        throw new LuaRuntimeException(context.State, "'setn' is obsolete");
    }

    public ValueTask<int> MaxNumber(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var max = 0d;
        foreach (var pair in context.GetTableArgument(0))
        {
            context.State.Budget.Spend(1);
            if (pair.Key.Type == LuaValueType.Number)
                max = Math.Max(max, pair.Key.UnsafeReadDouble());
        }
        return new(context.Return(max));
    }

    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> ForEach(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var table = context.GetTableArgument(0);
        var function = context.GetArgument<LuaFunction>(1);
        var key = LuaValue.Nil;
        // The visitor can remove the key from the table. It stays on the stack, where the memory limit sees it.
        var stack = context.State.Stack;
        var keySlot = stack.Count;
        stack.Push(key);
        while (true)
        {
            context.State.Budget.Spend(1);
            switch (table.TryGetNextStatus(key, out var pair))
            {
                case LuaNextStatus.Found:
                    break;
                case LuaNextStatus.InvalidKey:
                    throw new LuaRuntimeException(context.State, "invalid key to 'next'", 0);
                default:
                    return context.Return();
            }
            key = pair.Key;
            stack.Get(keySlot) = key;
            var visit = CallVisitorAsync(context.State, function, key, pair.Value, cancellationToken);
            pair = default;
            var result = await visit;
            if (result.Type != LuaValueType.Nil)
                return context.Return(result);
        }
    }

    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> ForEachInteger(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var table = context.GetTableArgument(0);
        var length = table.ArrayLength;
        var function = context.GetArgument<LuaFunction>(1);
        for (var i = 1; i <= length; i++)
        {
            context.State.Budget.Spend(1);
            var result = await CallVisitorAsync(context.State, function, i, table[i], cancellationToken);
            if (result.Type != LuaValueType.Nil)
                return context.Return(result);
        }
        return context.Return();
    }

    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    static async ValueTask<LuaValue> CallVisitorAsync(
        LuaState state,
        LuaFunction function,
        LuaValue key,
        LuaValue value,
        CancellationToken cancellationToken
    )
    {
        var stack = state.Stack;
        var top = stack.Count;
        state.NonYieldableCallCount++;
        try
        {
            stack.Push(key);
            stack.Push(value);
            // The stack has them now. An async method would keep its parameters until it ends, unseen by the memory limit.
            key = default;
            value = default;
            var count = await state.RunCoreAsync(function, 2, top, cancellationToken);
            return count > 0 ? stack.Get(top) : LuaValue.Nil;
        }
        finally
        {
            stack.PopUntil(top);
            state.NonYieldableCallCount--;
        }
    }

    public ValueTask<int> Remove(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var table = context.GetTableArgument(0);
        var length = table.ArrayLength;
        var index = context.GetIntegerArgument(1, length);
        if (index < 1 || index > length)
            return new(context.Return());
        if (table.TryRemoveWithinArray(index, length, out var removed))
            return new(context.Return(removed));
        var value = table[index];
        for (; index < length; index++)
        {
            context.State.Budget.Spend(1);
            table[index] = table[index + 1];
        }
        table[index] = LuaValue.Nil;
        return new(context.Return(value));
    }

    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> Sort(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var table = context.GetArgument<LuaTable>(0);

        var length = table.ArrayLength;
        var comparer = context.HasArgument(1) ? context.GetArgument<LuaFunction>(1) : null;
        // A __len result can extend beyond the backing array; use raw table keys.
        if (length > 1)
        {
            context.State.NonYieldableCallCount++;
            try
            {
                await AuxSortAsync(
                    context.State,
                    table,
                    0,
                    length - 1,
                    comparer,
                    cancellationToken
                );
            }
            finally
            {
                context.State.NonYieldableCallCount--;
            }
        }
        return context.Return();
    }

    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder))]
    async ValueTask AuxSortAsync(
        LuaState state,
        LuaTable table,
        int lo,
        int up,
        LuaFunction? comparer,
        CancellationToken cancellationToken
    )
    {
        while (lo < up)
        {
            if (
                await CompareAsync(
                    state,
                    comparer,
                    table.GetIntegerValue(up + 1),
                    table.GetIntegerValue(lo + 1),
                    cancellationToken
                )
            )
            {
                Swap(table, lo, up);
            }

            if (up - lo == 1)
            {
                return;
            }

            var pivotIndex = (lo + up) / 2;
            if (
                await CompareAsync(
                    state,
                    comparer,
                    table.GetIntegerValue(pivotIndex + 1),
                    table.GetIntegerValue(lo + 1),
                    cancellationToken
                )
            )
            {
                Swap(table, pivotIndex, lo);
            }
            else if (
                await CompareAsync(
                    state,
                    comparer,
                    table.GetIntegerValue(up + 1),
                    table.GetIntegerValue(pivotIndex + 1),
                    cancellationToken
                )
            )
            {
                Swap(table, pivotIndex, up);
            }

            if (up - lo == 2)
            {
                return;
            }

            Swap(table, pivotIndex, up - 1);
            pivotIndex = await PartitionAsync(state, table, lo, up, comparer, cancellationToken);

            if (pivotIndex - lo < up - pivotIndex)
            {
                var sortTask = AuxSortAsync(
                    state,
                    table,
                    lo,
                    pivotIndex - 1,
                    comparer,
                    cancellationToken
                );
                if (!sortTask.IsCompletedSuccessfully)
                {
                    await sortTask;
                }

                lo = pivotIndex + 1;
            }
            else
            {
                var sortTask = AuxSortAsync(
                    state,
                    table,
                    pivotIndex + 1,
                    up,
                    comparer,
                    cancellationToken
                );
                if (!sortTask.IsCompletedSuccessfully)
                {
                    await sortTask;
                }

                up = pivotIndex - 1;
            }
        }
    }

    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    async ValueTask<int> PartitionAsync(
        LuaState state,
        LuaTable table,
        int lo,
        int up,
        LuaFunction? comparer,
        CancellationToken cancellationToken
    )
    {
        var pivot = table.GetIntegerValue(up);
        // The comparer can remove the pivot from the table. It stays on the stack, where the memory limit sees it.
        var stack = state.Stack;
        var pivotSlot = stack.Count;
        stack.Push(pivot);
        var i = lo;
        var j = up - 1;

        while (true)
        {
            while (
                await CompareAsync(
                    state,
                    comparer,
                    table.GetIntegerValue((++i) + 1),
                    pivot,
                    cancellationToken
                )
            )
            {
                if (i == up - 1)
                {
                    throw new LuaRuntimeException(state, "invalid order function for sorting");
                }
            }

            while (
                await CompareAsync(
                    state,
                    comparer,
                    pivot,
                    table.GetIntegerValue((--j) + 1),
                    cancellationToken
                )
            )
            {
                if (j < i)
                {
                    throw new LuaRuntimeException(state, "invalid order function for sorting");
                }
            }

            if (j < i)
            {
                Swap(table, up - 1, i);
                stack.PopUntil(pivotSlot);
                return i;
            }

            Swap(table, i, j);
        }
    }

    ValueTask<bool> CompareAsync(
        LuaState state,
        LuaFunction? comparer,
        LuaValue left,
        LuaValue right,
        CancellationToken cancellationToken
    )
    {
        if (comparer == null)
        {
            state.Budget.Spend(1);
            if (left.TryReadString(out var text))
                state.Budget.SpendLength(text.Length);
            return state.LessThanCoreAsync(left, right, cancellationToken);
        }

        var stack = state.Stack;
        var top = stack.Count;
        stack.Push(left);
        stack.Push(right);

        var runTask = state.RunCoreAsync(comparer, 2, top, cancellationToken);
        if (runTask.IsCompletedSuccessfully)
        {
            var returnCount = runTask.GetAwaiter().GetResult();
            var result = returnCount > 0 && state.Stack.Get(top).ToBoolean();
            stack.PopUntil(top);
            return new(result);
        }

        return AwaitCompareAsync(state, top, runTask);
    }

    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    static async ValueTask<bool> AwaitCompareAsync(LuaState state, int top, ValueTask<int> runTask)
    {
        try
        {
            var returnCount = await runTask;
            return returnCount > 0 && state.Stack.Get(top).ToBoolean();
        }
        finally
        {
            state.Stack.PopUntil(top);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void Swap(LuaTable table, int i, int j)
    {
        table.SwapIntegerValues(i + 1, j + 1);
    }

    public ValueTask<int> Unpack(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var table = context.GetTableArgument(0);
        var first = (long)context.GetIntegerArgument(1, 1);
        var last = (long)(context.HasArgument(2) ? context.GetIntegerArgument(2) : table.ArrayLength);
        if (first > last)
            return new(context.Return());
        var count = last - first + 1;
        // Lua 5.1 allows a C function 8,000 stack slots, arguments included.
        if (count + context.ArgumentCount > MaxResults)
            throw new LuaRuntimeException(context.State, "too many results to unpack");
        context.State.Budget.Spend((int)count);
        try
        {
            table.CopyIntegerValues(first, context.GetReturnBuffer((int)count));
        }
        catch (LuaStackOverflowException)
        {
            throw new LuaRuntimeException(context.State, "too many results to unpack");
        }
        return new((int)count);
    }
}
