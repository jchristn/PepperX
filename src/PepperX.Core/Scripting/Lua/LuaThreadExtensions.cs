// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Threading;
using System.Runtime.CompilerServices;

namespace PepperX.Core.Scripting.Lua;

internal static class LuaThreadExtensions
{
    // The budget holds the token of the run, so one check covers time, aborts and cancellation.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void ThrowIfCancellationRequested(
        this LuaState state,
        CancellationToken cancellationToken
    ) => state.Budget.Spend(1);
}
