// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Runtime.InteropServices;

namespace PepperX.Core.Scripting.Lua.Runtime;

[StructLayout(LayoutKind.Auto)]
internal struct CallStackFrame
{
    public required int Base;
    public required int ReturnBase;
    public required LuaFunction Function;
    public required int VariableArgumentCount;
    public int CallerInstructionIndex;
    internal CallStackFrameFlags Flags;

    internal bool IsTailCall =>
        (Flags & CallStackFrameFlags.TailCall) == CallStackFrameFlags.TailCall;
}

[Flags]
internal enum CallStackFrameFlags
{
    // None = 0,
    ReversedLe = 1,
    TailCall = 2,
}
