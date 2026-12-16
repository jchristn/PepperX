// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using PepperX.Core.Scripting.Lua.CodeAnalysis;

namespace PepperX.Core.Scripting.Lua.Runtime;

internal sealed class Prototype(
    string chunkName,
    int lineDefined,
    int lastLineDefined,
    int parameterCount,
    int maxStackSize,
    bool hasVariableArguments,
    LuaValue[] constants,
    Instruction[] code,
    Prototype[] childPrototypes,
    int[] lineInfo,
    LocalVariable[] localVariables,
    UpValueDesc[] upValues
)
{
    /// <summary>The representation of strings in this prototype and its bytecode.</summary>
    public LuaStringMode StringMode { get; init; }

    public ReadOnlySpan<LuaValue> Constants => constants;

    public ReadOnlySpan<Instruction> Code => code;

    public ReadOnlySpan<Prototype> ChildPrototypes => childPrototypes;

    public ReadOnlySpan<int> LineInfo => lineInfo;

    public ReadOnlySpan<LocalVariable> LocalVariables => localVariables;

    public ReadOnlySpan<UpValueDesc> UpValues => upValues;

    internal long Size { get; } =
        200
        + (constants.Length * 24L)
        + (code.Length * 4L)
        + (childPrototypes.Length * 8L)
        + (lineInfo.Length * 4L)
        + (localVariables.Length * 16L)
        + (upValues.Length * 16L);

    public readonly string ChunkName = chunkName;
    public readonly int LineDefined = lineDefined,
        LastLineDefined = lastLineDefined;
    public readonly int ParameterCount = parameterCount,
        MaxStackSize = maxStackSize;
    public readonly bool HasVariableArguments = hasVariableArguments;
}
