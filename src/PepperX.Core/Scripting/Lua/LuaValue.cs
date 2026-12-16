// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using PepperX.Core.Scripting.Lua.Internal;
using PepperX.Core.Scripting.Lua.Internal.CompilerServices;
using PepperX.Core.Scripting.Lua.Runtime;

namespace PepperX.Core.Scripting.Lua;

internal enum LuaValueType : byte
{
    Nil,
    Boolean,
    String,
    Number,
    Function,
    Thread,
    LightUserData,
    UserData,
    Table,
}

[StructLayout(LayoutKind.Auto)]
internal readonly struct LuaValue : IEquatable<LuaValue>
{
    public static readonly LuaValue Nil = default;

    public readonly LuaValueType Type;
    readonly double value;
    readonly object? referenceValue;

    internal LuaValue(LuaValueType type, double value, object? referenceValue)
    {
        Type = type;
        this.value = value;
        this.referenceValue = referenceValue;
    }

    public bool TryRead<T>(out T result)
    {
        var t = typeof(T);

        if (t == typeof(LuaValue))
        {
            var v = this;
            result = (T)(object)v;
            return true;
        }

        switch (Type)
        {
            case LuaValueType.Number:
                if (t == typeof(float))
                {
                    var v = (float)value;
                    result = (T)(object)v;
                    return true;
                }
                else if (t == typeof(double))
                {
                    var v = value;
                    result = (T)(object)v;
                    return true;
                }
                else if (t == typeof(int))
                {
                    if (!MathEx.IsInteger(value) || value < int.MinValue || value > int.MaxValue)
                    {
                        break;
                    }

                    var v = (int)value;
                    result = (T)(object)v;
                    return true;
                }
                else if (t == typeof(long))
                {
                    // The upper bound is exclusive: long.MaxValue rounds to 2^63 as a double.
                    if (
                        !MathEx.IsInteger(value)
                        || value < long.MinValue
                        || value >= 9223372036854775808d
                    )
                    {
                        break;
                    }

                    var v = (long)value;
                    result = (T)(object)v;
                    return true;
                }
                else if (t == typeof(uint))
                {
                    if (!MathEx.IsInteger(value) || value < 0 || value > uint.MaxValue)
                    {
                        break;
                    }

                    var v = (uint)value;
                    result = (T)(object)v;
                    return true;
                }
                else if (t == typeof(ulong))
                {
                    if (!MathEx.IsInteger(value) || value < 0 || value >= 18446744073709551616d)
                    {
                        break;
                    }

                    var v = (ulong)value;
                    result = (T)(object)v;
                    return true;
                }
                else if (t == typeof(object))
                {
                    result = (T)(object)value;
                    return true;
                }
                else
                {
                    break;
                }
            case LuaValueType.Boolean:
                if (t == typeof(bool))
                {
                    var v = value != 0;
                    result = (T)(object)v;
                    return true;
                }
                else if (t == typeof(object))
                {
                    result = (T)(object)(value != 0);
                    return true;
                }
                else
                {
                    break;
                }
            case LuaValueType.String:
                if (t == typeof(string))
                {
                    var v = referenceValue!;
                    result = (T)(object)v;
                    return true;
                }
                else if (t == typeof(double))
                {
                    result = default!;
                    var parsed = TryParseToDouble(out var number);
                    result = (T)(object)number;
                    return parsed;
                }
                else if (t == typeof(object))
                {
                    result = (T)referenceValue!;
                    return true;
                }
                else
                {
                    break;
                }
            case LuaValueType.Function:
                if (t == typeof(LuaFunction))
                {
                    var v = referenceValue!;
                    result = (T)(object)v;
                    return true;
                }
                else if (t.IsSubclassOf(typeof(LuaFunction)) && referenceValue is T function)
                {
                    result = function;
                    return true;
                }
                else if (t == typeof(object))
                {
                    result = (T)referenceValue!;
                    return true;
                }
                else
                {
                    break;
                }
            case LuaValueType.Thread:
                if (t == typeof(LuaState))
                {
                    var v = referenceValue!;
                    result = (T)(object)v;
                    return true;
                }
                else if (t == typeof(object))
                {
                    result = (T)referenceValue!;
                    return true;
                }
                else
                {
                    break;
                }
            case LuaValueType.LightUserData:
            {
                if (referenceValue is T tValue)
                {
                    result = tValue;
                    return true;
                }

                break;
            }
            case LuaValueType.UserData:
                if (t == typeof(ILuaUserData) || typeof(ILuaUserData).IsAssignableFrom(t))
                {
                    if (referenceValue is T tValue)
                    {
                        result = tValue;
                        return true;
                    }

                    break;
                }
                else if (t == typeof(object))
                {
                    result = (T)referenceValue!;
                    return true;
                }
                else
                {
                    break;
                }
            case LuaValueType.Table:
                if (t == typeof(LuaTable))
                {
                    var v = referenceValue!;
                    result = (T)(object)v;
                    return true;
                }
                else if (t == typeof(object))
                {
                    result = (T)referenceValue!;
                    return true;
                }
                else
                {
                    break;
                }
        }

        result = default!;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryReadBool(out bool result)
    {
        if (Type == LuaValueType.Boolean)
        {
            result = value != 0;
            return true;
        }

        result = default!;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryReadNumber(out double result)
    {
        if (Type == LuaValueType.Number)
        {
            result = value;
            return true;
        }

        result = default!;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryReadTable(out LuaTable result)
    {
        if (Type == LuaValueType.Table)
        {
            result = (LuaTable)referenceValue!;
            return true;
        }

        result = default!;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryReadFunction(out LuaFunction result)
    {
        if (Type == LuaValueType.Function)
        {
            result = (LuaFunction)referenceValue!;
            return true;
        }

        result = default!;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryReadString(out string result)
    {
        if (Type == LuaValueType.String)
        {
            result = (string)referenceValue!;
            return true;
        }

        result = default!;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryReadDouble(out double result)
    {
        if (Type == LuaValueType.Number)
        {
            result = value;
            return true;
        }

        return TryParseToDouble(out result);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool TryReadOrSetDouble(ref LuaValue luaValue, out double result)
    {
        if (luaValue.Type == LuaValueType.Number)
        {
            result = luaValue.value;
            return true;
        }

        if (luaValue.TryParseToDouble(out result))
        {
            luaValue = result;
            return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal double UnsafeReadDouble()
    {
        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal string UnsafeReadString()
    {
        return ((string)referenceValue!);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal object UnsafeReadObject()
    {
        return referenceValue!;
    }

    internal int TextLength => Type == LuaValueType.String ? ((string)referenceValue!).Length : 0;

    bool TryParseToDouble(out double result)
    {
        if (Type != LuaValueType.String)
        {
            result = default!;
            return false;
        }

        return LuaNumber.TryParse((string)referenceValue!, out result);
    }

    public T Read<T>()
    {
        if (!TryRead<T>(out var result))
        {
            throw new InvalidOperationException(
                $"Cannot convert LuaValueType.{Type} to {typeof(T).FullName}."
            );
        }

        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal T UnsafeRead<T>()
    {
        switch (Type)
        {
            case LuaValueType.Boolean:
            {
                var v = value != 0;
                return (T)(object)v;
            }
            case LuaValueType.Number:
            {
                var v = value;
                return (T)(object)v;
            }
            case LuaValueType.String:
            case LuaValueType.Thread:
            case LuaValueType.Function:
            case LuaValueType.Table:
            case LuaValueType.LightUserData:
            case LuaValueType.UserData:
            {
                var v = referenceValue!;
                return (T)(object)v;
            }
        }

        return default!;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ToBoolean()
    {
        if (Type == LuaValueType.Boolean)
        {
            return value != 0;
        }

        if (Type is LuaValueType.Nil)
        {
            return false;
        }

        return true;
    }

    public static LuaValue FromObject(object obj)
    {
        return obj switch
        {
            null => Nil,
            LuaValue luaValue => luaValue,
            bool boolValue => boolValue,
            double doubleValue => doubleValue,
            string stringValue => stringValue,
            LuaFunction luaFunction => luaFunction,
            LuaTable luaTable => luaTable,
            LuaState luaThread => luaThread,
            ILuaUserData userData => FromUserData(userData),
            int intValue => intValue,
            long longValue => longValue,
            uint uintValue => uintValue,
            ulong ulongValue => ulongValue,
            float floatValue => floatValue,
            _ => new(obj),
        };
    }

    public static LuaValue FromUserData(ILuaUserData? userData)
    {
        if (userData is null)
        {
            return Nil;
        }

        return new(userData);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    LuaValue(object obj)
    {
        Type = LuaValueType.LightUserData;
        referenceValue = obj;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public LuaValue(bool value)
    {
        Type = LuaValueType.Boolean;
        this.value = value ? 1 : 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public LuaValue(double value)
    {
        Type = LuaValueType.Number;
        this.value = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public LuaValue(string value)
    {
        Type = LuaValueType.String;
        referenceValue = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public LuaValue(LuaFunction value)
    {
        Type = LuaValueType.Function;
        referenceValue = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public LuaValue(LuaTable value)
    {
        Type = LuaValueType.Table;
        referenceValue = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public LuaValue(LuaState value)
    {
        Type = LuaValueType.Thread;
        referenceValue = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public LuaValue(ILuaUserData value)
    {
        Type = LuaValueType.UserData;
        referenceValue = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator LuaValue(bool value)
    {
        return new(value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator LuaValue(double value)
    {
        return new(value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator LuaValue(string value)
    {
        return new(value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator LuaValue(LuaTable value)
    {
        return new(value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator LuaValue(LuaFunction value)
    {
        return new(value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator LuaValue(LuaState value)
    {
        return new(value);
    }

    static readonly ulong hashKey = NewHashKey();
    static readonly ulong hashMultiplier = NewHashKey() | 1;

    static ulong NewHashKey() =>
        BitConverter.ToUInt64(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));

    // Double's own hash folds 64 bits into 32 in a known way, so a script could choose numbers that all collide.
    // This one mixes every bit with keys that a script cannot know. Adding 0.0 makes -0 equal to 0.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int HashNumber(double number)
    {
        var high = Math.BigMul(
            BitConverter.DoubleToUInt64Bits(number + 0.0) ^ hashKey,
            hashMultiplier,
            out var low
        );
        var mixed = high ^ low;
        return (int)(mixed ^ (mixed >> 32));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override int GetHashCode()
    {
        return Type switch
        {
            LuaValueType.Nil => 0,
            LuaValueType.Boolean => value.GetHashCode(),
            LuaValueType.Number => HashNumber(value),
            LuaValueType.String => ((string)referenceValue!).GetHashCode(),
            _ => RuntimeHelpers.GetHashCode(referenceValue!),
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Equals(LuaValue other)
    {
        if (other.Type != Type)
        {
            return false;
        }

        return Type switch
        {
            LuaValueType.Nil => true,
            LuaValueType.Boolean or LuaValueType.Number => other.value == value,
            LuaValueType.String => ((string)other.referenceValue!)
                == ((string)referenceValue!),
            _ => other.referenceValue == referenceValue,
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool EqualsForDict(LuaValue other)
    {
        return other.Type == Type
            && Type switch
            {
                LuaValueType.Boolean or LuaValueType.Number => other.value == value,
                LuaValueType.String => ((string)other.referenceValue!)
                    == ((string)referenceValue!),
                _ => other.referenceValue == referenceValue,
            };
    }

    public override bool Equals(object? obj)
    {
        return obj is LuaValue value1 && Equals(value1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(LuaValue a, LuaValue b)
    {
        return a.Equals(b);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(LuaValue a, LuaValue b)
    {
        return !a.Equals(b);
    }

    public override string ToString()
    {
        return Type switch
        {
            LuaValueType.Nil => "nil",
            LuaValueType.Boolean => Read<bool>() ? "true" : "false",
            LuaValueType.String => Read<string>(),
            LuaValueType.Number => Read<double>().ToString(CultureInfo.InvariantCulture),
            LuaValueType.Function => "function: <opaque>",
            LuaValueType.Thread => "thread: <opaque>",
            LuaValueType.Table => "table: <opaque>",
            LuaValueType.LightUserData => "userdata: <opaque>",
            LuaValueType.UserData => "userdata: <opaque>",
            _ => "",
        };
    }

    internal string ToLuaString(LuaNumberFormat format) =>
        Type == LuaValueType.Number ? NumberFormatter.Format(value, format) : ToString();

    public string TypeToString()
    {
        return ToString(Type);
    }

    public static string ToString(LuaValueType type)
    {
        return type switch
        {
            LuaValueType.Nil => "nil",
            LuaValueType.Boolean => "boolean",
            LuaValueType.String => "string",
            LuaValueType.Number => "number",
            LuaValueType.Function => "function",
            LuaValueType.Thread => "thread",
            LuaValueType.Table => "table",
            LuaValueType.LightUserData => "light userdata",
            LuaValueType.UserData => "userdata",
            _ => "",
        };
    }

    public static bool TryGetLuaValueType(Type type, out LuaValueType result)
    {
        if (
            type == typeof(double)
            || type == typeof(float)
            || type == typeof(int)
            || type == typeof(long)
            || type == typeof(uint)
            || type == typeof(ulong)
        )
        {
            result = LuaValueType.Number;
            return true;
        }
        else if (type == typeof(bool))
        {
            result = LuaValueType.Boolean;
            return true;
        }
        else if (type == typeof(string))
        {
            result = LuaValueType.String;
            return true;
        }
        else if (type == typeof(LuaFunction) || type.IsSubclassOf(typeof(LuaFunction)))
        {
            result = LuaValueType.Function;
            return true;
        }
        else if (type == typeof(LuaTable))
        {
            result = LuaValueType.Table;
            return true;
        }
        else if (type == typeof(LuaState))
        {
            result = LuaValueType.Thread;
            return true;
        }
        else if (type == typeof(ILuaUserData) || type.IsAssignableFrom(typeof(ILuaUserData)))
        {
            result = LuaValueType.UserData;
            return true;
        }

        result = default;
        return false;
    }

    internal ValueTask<int> CallToStringAsync(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        if (this.TryGetMetamethod(context.GlobalState, Metamethods.ToString, out var metamethod))
        {
            return CallMetamethodAsync(context.State, metamethod, this, cancellationToken);
        }
        else
        {
            context.State.Stack.Push(ToLuaString(context.State.Platform.NumberFormat));
            return new(1);
        }

        [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
        static async ValueTask<int> CallMetamethodAsync(
            LuaState state,
            LuaValue metamethod,
            LuaValue value,
            CancellationToken cancellationToken
        )
        {
            var stack = state.Stack;
            var top = stack.Count;
            state.NonYieldableCallCount++;
            try
            {
                stack.Push(metamethod);
                stack.Push(value);
                // The stack has them now. An async method would keep its parameters until it ends, unseen by the memory limit.
                metamethod = default;
                value = default;
                var count = await LuaVirtualMachine.Call(state, top, top, cancellationToken);
                var result = count > 0 ? stack.Get(top) : Nil;
                stack.SetTop(top + 1);
                // Lua 5.1 returns whatever __tostring returns.
                stack.FastGet(top) = result;
                return 1;
            }
            catch
            {
                stack.PopUntil(top);
                throw;
            }
            finally
            {
                state.NonYieldableCallCount--;
            }
        }
    }
}
