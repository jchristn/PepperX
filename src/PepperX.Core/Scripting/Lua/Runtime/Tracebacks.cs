// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using PepperX.Core.Scripting.Lua.Internal;

namespace PepperX.Core.Scripting.Lua.Runtime;

internal class Traceback(LuaState state, ReadOnlySpan<CallStackFrame> stackFrames)
{
    readonly CallStackFrame[] stackFramesArray = stackFrames.ToArray();

    internal LuaGlobalState GlobalState => state.GlobalState;

    public LuaState State => state;
    public LuaFunction RootFunc => StackFrames[0].Function;
    public ReadOnlySpan<CallStackFrame> StackFrames => stackFramesArray;

    /// <summary>
    /// Finds the instruction that a level of the stack is running. Level 1 is the caller of the current
    /// function. As in Lua 5.1, library functions and callers replaced by a tail call have no position.
    /// </summary>
    internal static (Prototype? Prototype, int Pc) FindPosition(LuaState state, int level)
    {
        if (level < 1)
            return default;
        var frames = state.GetCallStackFrames();
        for (var index = frames.Length - 1; index >= 0; index--)
        {
            ref readonly var frame = ref frames[index];
            if (frame.IsTailCall && --level == 0)
                return default;
            if (index == 0)
                break;
            if (--level == 0)
                return Check(
                    (frames[index - 1].Function as LuaClosure)?.Proto,
                    frame.CallerInstructionIndex
                );
        }

        return default;

        static (Prototype? Prototype, int Pc) Check(Prototype? prototype, int pc) =>
            prototype != null && (uint)pc < (uint)prototype.LineInfo.Length ? (prototype, pc) : default;
    }

    /// <summary>Finds the instruction that the innermost Lua function is running.</summary>
    internal static (Prototype? Prototype, int Pc) FindOrigin(LuaState state)
    {
        var frames = state.GetCallStackFrames();
        for (var index = frames.Length - 1; index > 0; index--)
        {
            if (frames[index - 1].Function is LuaClosure closure)
            {
                var pc = frames[index].CallerInstructionIndex;
                return (uint)pc < (uint)closure.Proto.LineInfo.Length ? (closure.Proto, pc) : default;
            }
        }

        return default;
    }

    internal static void WritePosition(ref PooledList<char> list, Prototype prototype, int pc)
    {
        var intFormatBuffer = (stackalloc char[15]);
        var shortSourceBuffer = (stackalloc char[LuaDebug.ShortSourceSize]);
        var len = LuaDebug.WriteShortSource(prototype.ChunkName, shortSourceBuffer);
        list.AddRange(shortSourceBuffer[..len]);
        list.AddRange(":");
        prototype
            .LineInfo[pc]
            .TryFormat(
                intFormatBuffer,
                out var charsWritten,
                provider: CultureInfo.InvariantCulture
            );
        list.AddRange(intFormatBuffer[..charsWritten]);
        list.AddRange(": ");
    }

    public int LastLine
    {
        get
        {
            var stackFrames = StackFrames;

            for (var index = stackFrames.Length - 1; index >= 1; index--)
            {
                var lastFunc = stackFrames[index - 1].Function;
                var frame = stackFrames[index];
                if (!frame.IsTailCall && lastFunc is LuaClosure closure)
                {
                    var p = closure.Proto;
                    if (
                        frame.CallerInstructionIndex < 0
                        || p.LineInfo.Length <= frame.CallerInstructionIndex
                    )
                    {
                        return default;
                    }

                    return p.LineInfo[frame.CallerInstructionIndex];
                }
            }

            return default;
        }
    }

    public int FirstLine
    {
        get
        {
            var stackFrames = StackFrames;

            for (var index = 1; index < stackFrames.Length; index++)
            {
                var lastFunc = stackFrames[index - 1].Function;
                var frame = stackFrames[index];
                if (!frame.IsTailCall && lastFunc is LuaClosure closure)
                {
                    var p = closure.Proto;
                    if (
                        frame.CallerInstructionIndex < 0
                        || p.LineInfo.Length <= frame.CallerInstructionIndex
                    )
                    {
                        return default;
                    }

                    return p.LineInfo[frame.CallerInstructionIndex];
                }
            }

            return default;
        }
    }

    public override string ToString()
    {
        return CreateTracebackMessage(GlobalState, StackFrames, LuaValue.Nil);
    }

    public string ToString(int skipFrames)
    {
        if (skipFrames < 0 || skipFrames >= StackFrames.Length)
        {
            return "stack traceback:\n";
        }

        return CreateTracebackMessage(GlobalState, StackFrames, LuaValue.Nil, skipFrames);
    }

    public static string CreateTracebackMessage(
        LuaState state,
        LuaValue message,
        int stackFramesSkipCount = 0
    )
    {
        return CreateTracebackMessage(
            state.GlobalState,
            state.GetCallStackFrames(),
            message,
            stackFramesSkipCount
        );
    }

    internal static string CreateTracebackMessage(
        LuaGlobalState globalState,
        ReadOnlySpan<CallStackFrame> stackFrames,
        LuaValue message,
        int skipCount = 0,
        bool abbreviate = false
    )
    {
        using var list = new PooledList<char>(64);
        if (message.Type is not LuaValueType.Nil)
        {
            list.AddRange(message.ToLuaString(globalState.Platform.NumberFormat));
            list.AddRange("\n");
        }

        list.AddRange("stack traceback:\n");
        var intFormatBuffer = (stackalloc char[15]);
        var shortSourceBuffer = (stackalloc char[LuaDebug.ShortSourceSize]);

        const int firstPartSize = 12;
        const int lastPartSize = 10;
        var firstIndex = stackFrames.Length - 1;
        var abbreviationIndex = -1;
        if (abbreviate)
        {
            if (firstIndex >= 0 && stackFrames[firstIndex].Function is LuaClosure)
                firstIndex--;
            // Lua 5.2's marker is at level 11, followed by the oldest 11 frames.
            if (firstIndex > firstPartSize + lastPartSize)
                abbreviationIndex = firstIndex - firstPartSize + 1;
            firstIndex -= Math.Max(skipCount, 0);
            skipCount = 0;
        }

        for (var index = firstIndex; index >= 0; index--)
        {
            if (index == abbreviationIndex)
            {
                list.AddRange("\t...\n");
                index = lastPartSize;
            }
            var lastFunc = stackFrames[index].Function;
            if (lastFunc is not null and not LuaClosure)
            {
                if (1 <= skipCount--)
                {
                    continue;
                }

                list.AddRange("\t[C#]: in function '");
                list.AddRange(lastFunc.Name);
                list.AddRange("'\n");
            }
            else if (lastFunc is LuaClosure closure)
            {
                if (index == stackFrames.Length - 1 || 1 <= skipCount--)
                {
                    continue;
                }

                var frame = stackFrames[index + 1];

                if (frame.IsTailCall)
                {
                    list.AddRange("\t(...tail calls...)\n");
                }

                var p = closure.Proto;
                list.AddRange("\t");
                var len = LuaDebug.WriteShortSource(p.ChunkName, shortSourceBuffer);
                list.AddRange(shortSourceBuffer[..len]);
                var line =
                    (uint)frame.CallerInstructionIndex < (uint)p.LineInfo.Length
                        ? p.LineInfo[frame.CallerInstructionIndex]
                        : 0;
                if (line > 0)
                {
                    list.AddRange(":");
                    line.TryFormat(
                        intFormatBuffer,
                        out var charsWritten,
                        provider: CultureInfo.InvariantCulture
                    );
                    list.AddRange(intFormatBuffer[..charsWritten]);
                }

                list.AddRange(": in ");
                if (p.LineDefined == 0)
                {
                    list.AddRange("main chunk");
                    list.Add('\n');
                    goto Next;
                }

                foreach (var pair in globalState.Environment.Dictionary)
                {
                    if (
                        pair.Key.TryReadString(out var name)
                        && pair.Value.TryReadFunction(out var result)
                        && result == closure
                    )
                    {
                        list.AddRange("function '");
                        list.AddRange(name);
                        list.AddRange("'\n");
                        goto Next;
                    }
                }

                var caller = index > 0 ? stackFrames[index - 1].Function : stackFrames[0].Function;
                if (index > 0 && caller is LuaClosure callerClosure)
                {
                    var t = LuaDebug.GetFuncName(
                        callerClosure.Proto,
                        stackFrames[index].CallerInstructionIndex,
                        out var name
                    );
                    if (t is not null)
                    {
                        if (t is "global")
                        {
                            list.AddRange("function '");
                            list.AddRange(name);
                            list.AddRange("'\n");
                        }
                        else
                        {
                            list.AddRange(t);
                            list.AddRange(" '");
                            list.AddRange(name);
                            list.AddRange("'\n");
                        }

                        goto Next;
                    }
                }

                list.AddRange("function <");
                list.AddRange(shortSourceBuffer[..len]);
                list.AddRange(":");
                {
                    p.LineDefined.TryFormat(
                        intFormatBuffer,
                        out var charsWritten,
                        provider: CultureInfo.InvariantCulture
                    );
                    list.AddRange(intFormatBuffer[..charsWritten]);
                    list.AddRange(">\n");
                }

                Next:
                ;
            }
        }

        return list.AsSpan()[..^1].ToString();
    }
}
