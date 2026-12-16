// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Buffers;
using PepperX.Core.Scripting.Lua.Runtime;

namespace PepperX.Core.Scripting.Lua.Standard.Internal;

/// <summary>A text buffer whose growth is charged to the budget before it happens.</summary>
sealed class LuaTextBuilder(LuaBudget budget, int capacity) : IDisposable
{
    char[] buffer = NewBuffer(budget, Math.Max(16, capacity));
    int length;
    long held = Math.Max(16, capacity) * 2L;

    static char[] NewBuffer(LuaBudget budget, int size)
    {
        budget.Hold(size * 2L);
        return new char[size];
    }

    public void Append(char value)
    {
        if (length == buffer.Length)
            Grow(1);
        buffer[length++] = value;
    }

    public void Append(ReadOnlySpan<char> text)
    {
        if (text.Length > buffer.Length - length)
            Grow(text.Length);
        text.CopyTo(buffer.AsSpan(length));
        length += text.Length;
        budget.SpendLength(text.Length);
    }

    public void Append(string text) => Append(text.AsSpan());

    public void Append(string text, int start, int count) => Append(text.AsSpan(start, count));

    void Grow(int extra)
    {
        var needed = (long)length + extra;
        var size = Math.Max(needed, Math.Min(buffer.Length * 2L, Array.MaxLength));
        // The old buffer is garbage afterwards; only the new one stays held.
        budget.Release(held);
        held = size * 2;
        budget.Hold(held);
        if (size > Array.MaxLength)
            throw new LuaRuntimeException(null, "resulting string too large");
        Array.Resize(ref buffer, (int)size);
    }

    public ReadOnlySpan<char> AsSpan() => buffer.AsSpan(0, length);

    /// <summary>Gives the memory back to the budget, also after an error that a script can catch.</summary>
    public void Dispose()
    {
        budget.Release(held);
        held = 0;
    }

    public string Build()
    {
        budget.ChargeString(length);
        Dispose();
        return new string(buffer, 0, length);
    }
}
