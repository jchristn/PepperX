// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Runtime.CompilerServices;
using PepperX.Core.Scripting.Lua.Internal;

namespace PepperX.Core.Scripting.Lua.Runtime;

/// <summary>
/// Adds up the size of everything a script can still reach. It uses an explicit work list,
/// so the shape of the data cannot exhaust the native stack.
/// </summary>
sealed class LuaHeapTracer(LuaGlobalState global, List<LuaState> resumed)
{
    internal const int ValueSize = 24;
    internal const int EntrySize = 56 + sizeof(int);
    internal const int TableSize = 152;
    internal const int ClosureSize = 72;
    internal const int NativeClosureSize = 176;
    internal const int UpValueSize = 64;
    internal const int FrameSize = 48;
    internal const int ThreadSize = 10240;

    // With the stacks that a new thread starts with.
    internal const int NewThreadSize = 17408;

    readonly HashSet<object> seen = new(ReferenceEqualityComparer.Instance);
    readonly Stack<object> work = new();
    long size;

    internal long Visited { get; private set; }

    internal long Run()
    {
        AddObject(global.MainThread);
        foreach (var state in resumed)
            AddObject(state);
        AddObject(global.Environment);
        AddObject(global.Registry);
        global.AddMetatables(this);
        while (work.TryPop(out var item))
        {
            Visited++;
            switch (item)
            {
                case LuaTable table:
                    AddSize(TableSize + table.Trace(this));
                    break;
                case LuaClosure closure:
                    size += ClosureSize + (closure.UpValues.Length * 8);
                    AddObject(closure.Proto);
                    foreach (var upValue in closure.UpValues)
                        AddObject(upValue);
                    break;
                case CSharpClosure closure:
                    size += NativeClosureSize + (closure.UpValues.Length * ValueSize);
                    AddRange(closure.UpValues);
                    break;
                case UpValue upValue:
                    size += UpValueSize;
                    Add(upValue.GetValue());
                    break;
                case LuaState state:
                    AddSize(ThreadSize + state.Trace(this));
                    break;
                case Prototype prototype:
                    size += prototype.Size;
                    AddRange(prototype.Constants);
                    // A script chooses these names, and each can be as long as its source.
                    AddText(prototype.ChunkName);
                    foreach (ref readonly var variable in prototype.LocalVariables)
                        AddText(variable.Name);
                    foreach (ref readonly var upValue in prototype.UpValues)
                        AddText(upValue.Name);
                    Visited += (prototype.LocalVariables.Length + prototype.UpValues.Length) / 4;
                    foreach (var child in prototype.ChildPrototypes)
                        AddObject(child);
                    break;
            }
        }
        return size;
    }

    // Not "size += x.Trace(this)": that reads the size before the call and loses what the call adds.
    void AddSize(long bytes) => size += bytes;

    internal void AddObject(object? item)
    {
        if (item != null && seen.Add(item))
            work.Push(item);
    }

    internal void AddRange(ReadOnlySpan<LuaValue> values)
    {
        Visited += values.Length / 8;
        foreach (ref readonly var value in values)
            Add(value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Add(in LuaValue value)
    {
        if (value.Type is LuaValueType.Nil or LuaValueType.Number or LuaValueType.Boolean)
            return;
        AddReference(value);
    }

    void AddText(string? text)
    {
        if (text != null && seen.Add(text))
        {
            Visited++;
            size += 24 + (text.Length * 2L);
        }
    }

    void AddReference(in LuaValue value)
    {
        if (value.Type == LuaValueType.String)
        {
            AddText(value.UnsafeReadString());
        }
        else if (value.Type is LuaValueType.Table or LuaValueType.Function or LuaValueType.Thread)
            AddObject(value.UnsafeReadObject());
    }
}
