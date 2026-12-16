// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Threading;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using PepperX.Core.Scripting.Lua.Internal;
using PepperX.Core.Scripting.Lua.Platforms;
using PepperX.Core.Scripting.Lua.Runtime;
using PepperX.Core.Scripting.Lua.Standard.Internal;

namespace PepperX.Core.Scripting.Lua;

sealed class LuaGlobalState
{
    // states
    readonly LuaState mainState;
    readonly LuaTable environment;
    readonly LuaTable registry;
    internal readonly LuaBudget Budget;
    internal readonly LuaRandom Random = new(0);

    FastStackCore<LuaDebug.LuaDebugBuffer> debugBufferPool;

    public LuaPlatform Platform { get; set; }

    /// <summary>What the host keeps for this state, shared by its coroutines.</summary>
    internal object? HostData;

    // Active host entries and coroutine resumes; yielded frames do not count.
    internal int ActiveExecutions;

    // Coroutines share this policy so Lua code cannot reset the limit by creating a new thread.
    internal int MaxCallDepth = 19_999;

    internal ref FastStackCore<LuaDebug.LuaDebugBuffer> DebugBufferPool => ref debugBufferPool;

    public LuaTable Environment => environment;
    public LuaTable Registry => registry;
    public LuaState MainThread => mainState;

    // metatables
    LuaTable? nilMetatable;
    LuaTable? numberMetatable;
    LuaTable? stringMetatable;
    LuaTable? booleanMetatable;
    LuaTable? functionMetatable;
    LuaTable? stateMetatable;
    LuaTable? lightUserDataMetatable;

    public static LuaGlobalState Create(LuaPlatform? platform = null)
    {
        LuaGlobalState globalState = new(platform ?? LuaPlatform.Default);
        return globalState;
    }

    LuaGlobalState(LuaPlatform platform)
    {
        Budget = new(this);
        mainState = new(this);
        environment = new(8, 8, Budget);
        registry = new(8, 8, Budget);
        Platform = platform;
    }

    internal void AddMetatables(LuaHeapTracer tracer)
    {
        tracer.AddObject(nilMetatable);
        tracer.AddObject(numberMetatable);
        tracer.AddObject(stringMetatable);
        tracer.AddObject(booleanMetatable);
        tracer.AddObject(functionMetatable);
        tracer.AddObject(stateMetatable);
        tracer.AddObject(lightUserDataMetatable);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryGetMetatable(LuaValue value, [NotNullWhen(true)] out LuaTable? result)
    {
        result = value.Type switch
        {
            LuaValueType.Nil => nilMetatable,
            LuaValueType.Boolean => booleanMetatable,
            LuaValueType.String => stringMetatable,
            LuaValueType.Number => numberMetatable,
            LuaValueType.Function => functionMetatable,
            LuaValueType.Thread => stateMetatable,
            LuaValueType.LightUserData => lightUserDataMetatable,
            LuaValueType.UserData => value.UnsafeRead<ILuaUserData>().Metatable,
            LuaValueType.Table => value.UnsafeRead<LuaTable>().Metatable,
            _ => null,
        };

        return result != null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetMetatable(LuaValue value, LuaTable metatable)
    {
        switch (value.Type)
        {
            case LuaValueType.Nil:
                nilMetatable = metatable;
                break;
            case LuaValueType.Boolean:
                booleanMetatable = metatable;
                break;
            case LuaValueType.String:
                stringMetatable = metatable;
                break;
            case LuaValueType.Number:
                numberMetatable = metatable;
                break;
            case LuaValueType.Function:
                functionMetatable = metatable;
                break;
            case LuaValueType.Thread:
                stateMetatable = metatable;
                break;
            case LuaValueType.LightUserData:
                lightUserDataMetatable = metatable;
                break;
            case LuaValueType.UserData:
                value.UnsafeRead<ILuaUserData>().Metatable = metatable;
                break;
            case LuaValueType.Table:
                value.UnsafeRead<LuaTable>().Metatable = metatable;
                break;
        }
    }
}
