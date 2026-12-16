// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Collections.Generic;
using System.Collections;
using System.Runtime.CompilerServices;
using PepperX.Core.Scripting.Lua.Internal;
using PepperX.Core.Scripting.Lua.Runtime;

namespace PepperX.Core.Scripting.Lua;

internal sealed class LuaTable : IEnumerable<KeyValuePair<LuaValue, LuaValue>>
{
    public LuaTable()
        : this(8, 8) { }

    public LuaTable(int arrayCapacity, int dictionaryCapacity, LuaBudget? budget = null)
    {
        this.budget = budget;
        budget?.Charge(
            LuaHeapTracer.TableSize + (arrayCapacity * (long)LuaHeapTracer.ValueSize)
        );
        array = arrayCapacity > 1 ? new LuaValue[arrayCapacity] : [];
        dictionary = new(dictionaryCapacity, budget);
    }

    readonly LuaBudget? budget;

    internal long Trace(LuaHeapTracer tracer)
    {
        tracer.AddObject(metatable);
        tracer.AddRange(array);
        return (array.Length * (long)LuaHeapTracer.ValueSize) + dictionary.Trace(tracer);
    }

    LuaValue[] array;

    // Callers can retain a Span, Memory or ref, so freezing must detach the array first.
    bool hasWritableArrayReferences;
    readonly LuaValueDictionary dictionary;
    LuaTable? metatable;

    internal LuaValueDictionary Dictionary => dictionary;

    const int MaxArraySize = 1 << 24;
    const int MaxDistance = 1 << 12;

    public LuaValue this[LuaValue key]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if (key.Type is LuaValueType.Nil)
            {
                ThrowIndexIsNil();
            }

            if (TryGetInteger(key, out var index))
            {
                if (index > 0 && index <= array.Length)
                {
                    // Arrays in Lua are 1-origin...
                    return array[index - 1];
                }
            }

            if (dictionary.TryGetValue(key, out var value))
            {
                return value;
            }

            return LuaValue.Nil;
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set
        {
            ThrowIfReadOnly();
            if (key.Type is LuaValueType.Nil)
            {
                ThrowIndexIsNil();
            }

            if (key.TryReadNumber(out var d))
            {
                if (double.IsNaN(d))
                {
                    ThrowIndexIsNaN();
                }

                if (MathEx.IsInteger(d))
                {
                    var index = (int)d;

                    var distance = index - array.Length;
                    if (distance > MaxDistance)
                    {
                        dictionary[key] = value;
                        return;
                    }

                    if (0 < index && index < MaxArraySize && (distance <= 1 || BelongsInArray(index)))
                    {
                        // Include the last slot: consecutive keys beyond the array may already
                        // be in the hash part and must be brought into the array. Interior writes
                        // do not need this hash lookup.
                        if (index >= array.Length)
                        {
                            EnsureArrayCapacity(index);
                        }
                        array[index - 1] = value;
                        return;
                    }
                }
            }

            dictionary[key] = value;
        }
    }

    public int HashMapCount => dictionary.LiveCount;

    public int ArrayLength
    {
        get
        {
            // Any n with t[n] set and t[n + 1] nil is a valid length. Scripts depend on which one they
            // get, for example for {a, nil, b}, so this makes the same choice as Lua 5.1: the end of
            // the array if it is in use, else a binary search.
            var high = array.Length;
            var low = 0;
            if (high == 0 || array[high - 1].Type is not LuaValueType.Nil)
            {
                if (dictionary.Count == 0 || !ContainsKey(high + 1))
                    return high;
                low = high + 1;
                high = low * 2;
                while (ContainsKey(high))
                {
                    if (high > int.MaxValue / 2)
                        return high;
                    low = high;
                    high *= 2;
                }
                while (high - low > 1)
                {
                    var middle = low + ((high - low) >> 1);
                    if (ContainsKey(middle))
                        low = middle;
                    else
                        high = middle;
                }
                return low;
            }

            while (high - low > 1)
            {
                var middle = (low + high) >> 1;
                if (array[middle - 1].Type is LuaValueType.Nil)
                    high = middle;
                else
                    low = middle;
            }
            return low;
        }
    }

    public LuaTable? Metatable
    {
        get => metatable;
        set
        {
            ThrowIfReadOnly();
            metatable = value;
        }
    }

    /// <summary>Whether a script can change this table's entries and metatable.</summary>
    public bool IsReadOnly { get; private set; }

    /// <summary>
    /// Lets the host change a frozen table, for example to set the globals of the next script.
    /// No script may run until the table is frozen again.
    /// </summary>
    internal void Unfreeze() => IsReadOnly = false;

    /// <summary>
    /// Prevents changes to this table's entries and metatable.
    /// Referenced tables and userdata are not frozen.
    /// </summary>
    public void Freeze()
    {
        if (hasWritableArrayReferences)
        {
            // Detach writable views obtained before freezing.
            array = (LuaValue[])array.Clone();
            hasWritableArrayReferences = false;
        }
        IsReadOnly = true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetValue(LuaValue key, out LuaValue value)
    {
        if (key.Type is LuaValueType.Nil)
        {
            value = default;
            return false;
        }

        if (TryGetInteger(key, out var index))
        {
            if (index > 0 && index <= array.Length)
            {
                value = array[index - 1];
                return value.Type is not LuaValueType.Nil;
            }
        }

        return dictionary.TryGetValue(key, out value) && value.Type is not LuaValueType.Nil;
    }

    // Callers use SetExistingValue so nil writes update length and hash metadata.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ref LuaValue FindValueForWrite(LuaValue key)
    {
        ThrowIfReadOnly();
        if (key.Type is LuaValueType.Nil)
        {
            ThrowIndexIsNil();
        }

        if (TryGetInteger(key, out var index) && index > 0 && index <= array.Length)
            return ref array[index - 1];
        return ref dictionary.FindValue(key, out _);
    }

    public bool ContainsKey(LuaValue key) => TryGetValue(key, out _);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetExistingValue(LuaValue key, ref LuaValue existing, LuaValue value)
    {
        if (value.Type == LuaValueType.Nil)
            this[key] = value;
        else
            existing = value;
    }

    public LuaValue RemoveAt(int index)
    {
        ThrowIfReadOnly();
        var arrayIndex = index - 1;
        var value = array[arrayIndex];

        if (arrayIndex < array.Length - 1)
        {
            array.AsSpan(arrayIndex + 1).CopyTo(array.AsSpan(arrayIndex));
        }

        array[^1] = default;

        return value;
    }

    public void Insert(int index, LuaValue value)
    {
        ThrowIfReadOnly();
        var luaArrayLength = ArrayLength;
        if (index <= 0 || index > luaArrayLength + 1)
        {
            throw new IndexOutOfRangeException();
        }

        if (
            index >= array.Length
            || array.Length < 2
            || array[^1].Type != LuaValueType.Nil
            || array[^2].Type != LuaValueType.Nil
        )
        {
            EnsureArrayCapacity(array.Length + 1);
        }

        var arrayIndex = index - 1;
        if (arrayIndex < luaArrayLength)
        {
            array
                .AsSpan(arrayIndex, luaArrayLength - arrayIndex)
                .CopyTo(array.AsSpan(arrayIndex + 1));
        }

        array[arrayIndex] = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal LuaValue GetIntegerValue(int index)
    {
        return index > 0 && index <= array.Length ? array[index - 1] : this[index];
    }

    internal void CopyIntegerValues(long start, Span<LuaValue> destination)
    {
        if (start > 0 && start <= array.Length && destination.Length <= array.Length - start + 1)
        {
            array.AsSpan((int)start - 1, destination.Length).CopyTo(destination);
            return;
        }
        for (var i = 0; i < destination.Length; i++)
        {
            destination[i] = this[start + i];
        }
    }

    internal void SwapIntegerValues(int i, int j)
    {
        if (i > 0 && j > 0 && i <= array.Length && j <= array.Length)
        {
            ThrowIfReadOnly();
            (array[i - 1], array[j - 1]) = (array[j - 1], array[i - 1]);
        }
        else
        {
            (this[i], this[j]) = (this[j], this[i]);
        }
    }

    // Table-library moves stop at the Lua length, which may differ from both
    // ArrayLength and capacity. Keep host Insert/RemoveAt behavior separate.
    internal bool TryInsertWithinArray(int index, int length, LuaValue value)
    {
        if (index < 1 || length < 0 || length > array.Length || length >= MaxArraySize)
        {
            return false;
        }

        ThrowIfReadOnly();
        if (length + 1 >= array.Length)
        {
            EnsureArrayCapacity(length + 1);
        }
        var arrayIndex = index - 1;
        budget?.Spend((length - arrayIndex) >> 3);
        array.AsSpan(arrayIndex, length - arrayIndex).CopyTo(array.AsSpan(arrayIndex + 1));
        array[arrayIndex] = value;
        return true;
    }

    internal bool TryRemoveWithinArray(int index, int length, out LuaValue value)
    {
        if (length > array.Length)
        {
            value = default;
            return false;
        }

        ThrowIfReadOnly();
        var arrayIndex = index - 1;
        value = array[arrayIndex];
        budget?.Spend((length - index) >> 3);
        array.AsSpan(index, length - index).CopyTo(array.AsSpan(arrayIndex));
        array[length - 1] = default;
        return true;
    }

    public bool TryGetNext(LuaValue key, out KeyValuePair<LuaValue, LuaValue> pair) =>
        TryGetNextStatus(key, out pair) == LuaNextStatus.Found;

    /// <summary>
    /// Iterates the table like <c>next</c>. The status separates "iteration finished" from "the key
    /// is not in this table", which <c>next</c> reports as an error.
    /// </summary>
    internal LuaNextStatus TryGetNextStatus(LuaValue key, out KeyValuePair<LuaValue, LuaValue> pair)
    {
        var index = -1;
        if (key.Type is LuaValueType.Nil)
        {
            index = 0;
        }
        else if (TryGetInteger(key, out var integer) && integer > 0 && integer <= array.Length)
        {
            index = integer;
        }

        if (index != -1)
        {
            var span = array.AsSpan(index);
            for (var i = 0; i < span.Length; i++)
            {
                if (span[i].Type is not LuaValueType.Nil)
                {
                    budget?.Spend(i >> 3);
                    pair = new(index + i + 1, span[i]);
                    return LuaNextStatus.Found;
                }
            }

            budget?.Spend(span.Length >> 3);
            var hash = dictionary.GetEnumerator();
            if (hash.MoveNext())
            {
                pair = hash.Current;
                return LuaNextStatus.Found;
            }

            pair = default;
            return LuaNextStatus.End;
        }

        return dictionary.TryGetNext(key, out pair);
    }

    public void Clear()
    {
        ThrowIfReadOnly();
        array.AsSpan().Clear();
        dictionary.Clear();
        // Keep hasWritableArrayReferences: Clear does not detach retained writable views.
    }

    public Memory<LuaValue> GetArrayMemory()
    {
        ThrowIfReadOnly();
        hasWritableArrayReferences = true;
        return array.AsMemory();
    }

    public Span<LuaValue> GetArraySpan()
    {
        ThrowIfReadOnly();
        hasWritableArrayReferences = true;
        return array.AsSpan();
    }

    public ReadOnlySpan<LuaValue> GetArrayReadOnlySpan() => array;

    internal void SetArrayValues(int start, ReadOnlySpan<LuaValue> values)
    {
        ThrowIfReadOnly();
        EnsureArrayCapacity(start + values.Length, true);
        values.CopyTo(array.AsSpan(start));
    }

    // Lua 5.1 gives a key a place in the array if more than half of the places up to it are in use.
    // The count is limited to short arrays, where the length of a table with holes depends on it.
    bool BelongsInArray(int index)
    {
        return index <= MaxCountedSize && IsMostlyUsed(MathEx.NextPowerOfTwo(index), index);
    }

    const int MaxCountedSize = 64;

    bool IsMostlyUsed(int size, int newIndex)
    {
        var used = 1;
        for (var i = 1; i <= size && used <= size >> 1; i++)
        {
            if (
                i != newIndex
                && (
                    i <= array.Length
                        ? array[i - 1].Type is not LuaValueType.Nil
                        : dictionary.Count != 0 && ContainsKey(i)
                )
            )
                used++;
        }
        return used > size >> 1;
    }

    void EnsureArrayCapacity(int newCapacity, bool exact = false)
    {
        newCapacity = Math.Min(Math.Max(array.Length, newCapacity), MaxArraySize);
        while (
            newCapacity < MaxArraySize
            && dictionary.TryGetValue(newCapacity + 1, out var dictionaryValue)
            && dictionaryValue.Type is not LuaValueType.Nil
        )
        {
            newCapacity++;
        }
        if (array.Length >= newCapacity)
        {
            return;
        }

        var prevLength = array.Length;
        var newLength = exact ? newCapacity : MathEx.NextPowerOfTwo(newCapacity);
        if (!exact && dictionary.Count != 0)
        {
            for (var size = newLength * 2; size <= MaxCountedSize; size *= 2)
            {
                if (IsMostlyUsed(size, prevLength + 1))
                    newLength = size;
            }
        }

        budget?.Charge((newLength * (long)LuaHeapTracer.ValueSize) + (dictionary.Count * 16L));
        Array.Resize(ref array, newLength);
        if (hasWritableArrayReferences)
        {
            hasWritableArrayReferences = false;
        }

        using PooledList<(int, LuaValue)> indexList = new(dictionary.LiveCount);

        // Move some of the elements of the hash part to a newly allocated array
        foreach (var kv in dictionary)
        {
            if (TryGetInteger(kv.Key, out var index))
            {
                if (index > prevLength && index <= newLength)
                {
                    indexList.Add((index, kv.Value));
                }
            }
        }

        foreach (var (index, value) in indexList.AsSpan())
        {
            dictionary.Remove(index);
            array[index - 1] = value;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool TryGetInteger(LuaValue value, out int integer)
    {
        if (value.TryReadNumber(out var num) && MathEx.IsInteger(num))
        {
            integer = (int)num;
            return true;
        }

        integer = default;
        return false;
    }

    static void ThrowIndexIsNil()
    {
        throw new ArgumentException("table index is nil");
    }

    static void ThrowIndexIsNaN()
    {
        throw new ArgumentException("table index is NaN");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void ThrowIfReadOnly()
    {
        if (IsReadOnly)
        {
            ThrowReadOnly();
        }
    }

    static void ThrowReadOnly()
    {
        throw new InvalidOperationException("Attempt to modify a readonly table");
    }

    public LuaTableEnumerator GetEnumerator()
    {
        return new(this);
    }

    IEnumerator<KeyValuePair<LuaValue, LuaValue>> IEnumerable<
        KeyValuePair<LuaValue, LuaValue>
    >.GetEnumerator()
    {
        return new LuaTableEnumerator(this);
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return new LuaTableEnumerator(this);
    }

    public struct LuaTableEnumerator(LuaTable table) : IEnumerator<KeyValuePair<LuaValue, LuaValue>>
    {
        public KeyValuePair<LuaValue, LuaValue> Current => current;

        int index = -1;
        readonly int version = table.dictionary.Version;
        KeyValuePair<LuaValue, LuaValue> current = default;

        public bool MoveNext()
        {
            if (index < 0)
            {
                var arrayIndex = -index - 1;
                var span = table.array.AsSpan(arrayIndex);
                for (var i = 0; i < span.Length; i++)
                {
                    if (span[i].Type is not LuaValueType.Nil)
                    {
                        table.budget?.Spend(i >> 3);
                        current = new(arrayIndex + i + 1, span[i]);
                        index = -arrayIndex - i - 2;
                        return true;
                    }
                }

                table.budget?.Spend(span.Length >> 3);
                index = 0;
            }

            while (
                LuaValueDictionary.MoveNext(table.Dictionary, version, ref index, out current)
                && current.Value.Type is LuaValueType.Nil
            ) { }

            return current.Value.Type is not LuaValueType.Nil;
        }

        public void Reset() { }

        object IEnumerator.Current => Current;

        public void Dispose() { }
    }
}
