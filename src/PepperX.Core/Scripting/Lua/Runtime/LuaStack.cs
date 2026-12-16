// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using PepperX.Core.Scripting.Lua.Internal;

namespace PepperX.Core.Scripting.Lua.Runtime;

internal sealed class LuaStack(int initialSize = 256)
{
    internal const int MaxCapacity = 1000000;
    LuaValue[] array = new LuaValue[initialSize];
    int top;

    public int Count => top;
    internal int Capacity => array.Length;
    internal LuaBudget? Budget;

    public ref LuaValue this[int index] => ref Get(index);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EnsureCapacity(int newSize)
    {
        if (array.Length >= newSize)
        {
            return;
        }

        Resize(newSize);
        return;

        void Resize(int newSize)
        {
            if (newSize > MaxCapacity)
            {
                throw new LuaStackOverflowException();
            }
            var size = Math.Max(1, array.Length);
            while (size < newSize)
            {
                size *= 2;
            }

            if (MaxCapacity < size)
            {
                throw new LuaStackOverflowException();
            }

            Budget?.Charge(size * (long)LuaHeapTracer.ValueSize);
            Array.Resize(ref array, size);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void NotifyTop(int top)
    {
        if (this.top < top)
        {
            this.top = top;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Push(LuaValue value)
    {
        EnsureCapacity(top + 1);
        array[top] = value;
        top++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void PushRange(params ReadOnlySpan<LuaValue> values)
    {
        EnsureCapacity(top + values.Length);
        values.CopyTo(array.AsSpan()[top..]);
        top += values.Length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void PushRange(LuaValue first, LuaValue second)
    {
        EnsureCapacity(top + 2);
        array[top] = first;
        array[top + 1] = second;
        top += 2;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void PushRange(LuaValue first, LuaValue second, LuaValue third)
    {
        EnsureCapacity(top + 3);
        array[top] = first;
        array[top + 1] = second;
        array[top + 2] = third;
        top += 3;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void PushRange(LuaValue first, ReadOnlySpan<LuaValue> values)
    {
        EnsureCapacity(top + 1 + values.Length);
        values.CopyTo(array.AsSpan(top + 1));
        array[top] = first;
        top += 1 + values.Length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public LuaValue Pop()
    {
        if (top == 0)
        {
            ThrowEmptyStack();
        }

        top--;
        var item = array[top];
        array[top] = default;
        return item;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Pop(int count)
    {
        var newSize = top - count;
        if (newSize >= top)
        {
            return;
        }

        // Everything pushed is popped once, so this also pays for copying arguments and results.
        if (top - newSize > 64)
            Budget?.Debit((top - newSize) >> 2);
        array.AsSpan(newSize, top - newSize).Clear();
        top = newSize;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void PopUntil(int newSize)
    {
        if (newSize >= top)
        {
            return;
        }

        // Everything pushed is popped once, so this also pays for copying arguments and results.
        if (top - newSize > 64)
            Budget?.Debit((top - newSize) >> 2);
        array.AsSpan(newSize, top - newSize).Clear();
        top = newSize;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Clear()
    {
        array.AsSpan().Clear();
        top = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<LuaValue> AsSpan()
    {
        return new(array, 0, top);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<LuaValue> GetBuffer()
    {
        return array.AsSpan();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Memory<LuaValue> GetBufferMemory()
    {
        return array.AsMemory();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref LuaValue UnsafeGet(int index)
    {
        return ref array[index];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ref LuaValue Get(int index)
    {
        return ref array[index];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ref LuaValue FastGet(int index)
    {
        return ref array[index];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ref LuaValue GetWithNotifyTop(int index)
    {
        if (top <= index)
        {
            top = index + 1;
        }
        return ref array[index];
    }

    /// <summary>Bounds-checked view of the registers from a frame base to the end of the buffer.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Span<LuaValue> GetRegisters(int frameBase) => array.AsSpan(frameBase);

    static void ThrowEmptyStack()
    {
        throw new InvalidOperationException("Empty stack");
    }

    [DebuggerBrowsable(DebuggerBrowsableState.RootHidden)]
    Span<LuaValue> Span => AsSpan();

    internal void SetTop(int top)
    {
        EnsureCapacity(top);
        NotifyTop(top);
        PopUntil(top);
    }
}
