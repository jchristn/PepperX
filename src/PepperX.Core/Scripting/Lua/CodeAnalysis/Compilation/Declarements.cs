// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.IO;
using System.Runtime.CompilerServices;
using PepperX.Core.Scripting.Lua.Internal;

namespace PepperX.Core.Scripting.Lua.CodeAnalysis.Compilation;

struct TextReader(string source)
{
    public int Position;

    public (char, bool) Read()
    {
        return Position >= source.Length ? ('\0', false) : (source[Position++], true);
    }

    public bool TryRead(out char c)
    {
        if (Position >= source.Length)
        {
            c = '\0';
            return false;
        }

        c = source[Position++];
        return true;
    }

    public char Current => source[Position];

    public ReadOnlySpan<char> Span => source;

    public int Length => source.Length;
}

sealed class AssignmentTarget(AssignmentTarget? previous, ExprDesc exprDesc)
{
    public readonly AssignmentTarget? Previous = previous;
    public ExprDesc Description = exprDesc;
}

struct Label
{
    public string Name;
    public int Pc,
        Line;
    public int ActiveVariableCount;
}

class Block : IPoolNode<Block>
{
    public Block? Previous;
    public int FirstLabel,
        FirstGoto;
    public int ActiveVariableCount;
    public bool HasUpValue,
        IsLoop;

    Block() { }

    ref Block? IPoolNode<Block>.NextNode => ref Previous;

    static LinkedPool<Block> Pool;

    public static Block Get(
        Block? previous,
        int firstLabel,
        int firstGoto,
        int activeVariableCount,
        bool hasUpValue,
        bool isLoop
    )
    {
        if (!Pool.TryPop(out var block))
        {
            block = new();
        }

        block.Previous = previous;
        block.FirstLabel = firstLabel;
        block.FirstGoto = firstGoto;
        block.ActiveVariableCount = activeVariableCount;
        block.HasUpValue = hasUpValue;
        block.IsLoop = isLoop;

        return block;
    }

    public void Release()
    {
        Previous = null;
        Pool.TryPush(this);
    }
}

struct ExprDesc
{
    public Kind Kind;
    public int Index;
    public int Table;
    public Kind TableType;
    public int Info;
    public int T,
        F;
    public double Value;

    public readonly bool HasJumps()
    {
        return T != F;
    }

    public readonly bool IsNumeral()
    {
        return Kind == Kind.Number && T == Function.NoJump && F == Function.NoJump;
    }

    public readonly bool IsVariable()
    {
        return Kind is >= Kind.Local and <= Kind.Indexed;
    }

    public readonly bool HasMultipleReturns()
    {
        return Kind == Kind.Call || Kind == Kind.VarArg;
    }
}

enum Kind
{
    Void = 0,
    Nil = 1,
    True = 2,
    False = 3,
    Constant = 4,
    Number = 5,
    NonRelocatable = 6,
    Local = 7,
    UpValue = 8,
    Indexed = 9,
    Jump = 10,
    Relocatable = 11,
    Call = 12,
    VarArg = 13,
}
