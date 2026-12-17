// Vendored from Lua-CSharp (MIT) and modified for PepperX. See README.md in Scripting/Lua.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using PepperX.Core.Scripting.Lua.Internal;
using PepperX.Core.Scripting.Lua.Internal.CompilerServices;
using PepperX.Core.Scripting.Lua.Runtime;
using PepperX.Core.Scripting.Lua.Standard.Internal;

namespace PepperX.Core.Scripting.Lua.Standard;

internal sealed class StringLibrary
{
    public static readonly StringLibrary Instance = new();

    public StringLibrary()
    {
        var libraryName = "string";
        Functions =
        [
            new(libraryName, "byte", Byte),
            new(libraryName, "char", Char),
            new(libraryName, "dump", Dump),
            new(libraryName, "find", Find),
            new(libraryName, "format", Format),
            new(libraryName, "gfind", GMatch),
            new(libraryName, "gmatch", GMatch),
            new(libraryName, "gsub", GSub),
            new(libraryName, "len", Len),
            new(libraryName, "lower", Lower),
            new(libraryName, "match", Match),
            new(libraryName, "rep", Rep),
            new(libraryName, "reverse", Reverse),
            new(libraryName, "sub", Sub),
            new(libraryName, "upper", Upper),
        ];
    }

    public readonly LibraryFunction[] Functions;

    public ValueTask<int> Byte(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var s = context.GetStringArgument(0);
        var i = context.HasArgument(1) ? ReadStringIndex(context, 1) : 1;
        var j = context.HasArgument(2) ? ReadStringIndex(context, 2) : i;

        var span = StringHelper.Slice(s, i, j);
        var buffer = context.GetReturnBuffer(span.Length);
        for (var k = 0; k < span.Length; k++)
        {
            buffer[k] = span[k];
        }

        return new(span.Length);
    }

    public ValueTask<int> Char(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        if (context.ArgumentCount == 0)
        {
            return new(context.Return(""));
        }

        ValueStringBuilder builder = new(context.ArgumentCount);
        try
        {
            for (var i = 0; i < context.ArgumentCount; i++)
            {
                var arg = context.GetIntegerArgument(i);
                if (arg is < 0 or > 255)
                {
                    LuaRuntimeException.BadArgument(context.State, i + 1, "invalid value");
                }

                builder.Append((char)arg);
            }

            context.State.Budget.ChargeString(builder.Length);
            return new(context.Return(builder.ToString()));
        }
        finally
        {
            builder.Dispose();
        }
    }

    public ValueTask<int> Dump(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        // Compiled code can neither be written nor loaded.
        _ = context.GetArgument<LuaFunction>(0);
        throw new LuaRuntimeException(context.State, "unable to dump given function");
    }

    public ValueTask<int> Find(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        return FindAux(context, true);
    }

    public ValueTask<int> Format(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var format = context.GetStringArgument(0);
        context.State.Budget.Spend(format.Length >> 3);
        using LuaTextBuilder builder = new(context.State.Budget, format.Length);
        var parameterIndex = 1;

        for (var i = 0; i < format.Length; i++)
        {
            if (format[i] == '%')
            {
                i++;
                // escape
                if (i < format.Length && format[i] == '%')
                {
                    builder.Append('%');
                    continue;
                }

                if (parameterIndex >= context.ArgumentCount)
                    LuaRuntimeException.BadArgument(context.State, parameterIndex + 1, "no value");

                var leftJustify = false;
                var plusSign = false;
                var zeroPadding = false;
                var alternateForm = false;
                var blank = false;
                var width = 0;
                var precision = -1;

                // Lua 5.2 permits repeated flags, with at most five in total.
                var flagCount = 0;
                while (i < format.Length)
                {
                    switch (format[i])
                    {
                        case '-':
                            leftJustify = true;
                            break;
                        case '+':
                            plusSign = true;
                            break;
                        case '0':
                            zeroPadding = true;
                            break;
                        case '#':
                            alternateForm = true;
                            break;
                        case ' ':
                            blank = true;
                            break;
                        default:
                            goto PROCESS_WIDTH;
                    }
                    if (++flagCount > 5)
                        throw new LuaRuntimeException(
                            context.State,
                            "invalid format (repeated flags)"
                        );
                    i++;
                }

                PROCESS_WIDTH:

                // Process width
                if (i < format.Length && format[i] is >= '0' and <= '9')
                    width = ReadFormatDigits(context.State, format, ref i);

                // Process precision
                if (i < format.Length && format[i] == '.')
                {
                    i++;
                    precision = ReadFormatDigits(context.State, format, ref i);
                }

                if (i == format.Length)
                    throw new LuaRuntimeException(context.State, "invalid option '%' to 'format'");

                // Process conversion specifier
                var specifier = format[i];

                var parameter = parameterIndex++;
                string formattedValue;
                switch (specifier)
                {
                    case 'f':
                    case 'e':
                    case 'E':
                    case 'g':
                    case 'G':
                    {
                        var number = context.GetArgument<double>(parameter);
                        formattedValue = FormatFloat(
                            number,
                            specifier,
                            precision,
                            alternateForm,
                            context.State.Platform.NumberFormat
                        );
                        if (!MathEx.IsFinite(number))
                            zeroPadding = false;
                        if (formattedValue[0] != '-')
                            formattedValue = (plusSign ? "+" : blank ? " " : "") + formattedValue;
                        break;
                    }
                    case 's':
                        formattedValue = context.GetStringArgument(parameter);
                        // Lua hands the text to C's sprintf, which stops at a NUL, unless it is long and
                        // has no precision.
                        if (precision < 0 && formattedValue.Length >= 100)
                        {
                            builder.Append(formattedValue);
                            continue;
                        }
                        if (precision >= 0 && precision < formattedValue.Length)
                            formattedValue = formattedValue[..precision];
                        formattedValue = UntilNul(formattedValue);
                        break;
                    case 'q':
                    {
                        var quoted = context.GetStringArgument(parameter);
                        // Quoting can write four characters for one.
                        context.State.Budget.ChargeString(quoted.Length * 4L);
                        // Lua ignores width, precision, and flags for %q.
                        builder.Append(StringHelper.Quote(quoted));
                        continue;
                    }
                    case 'c':
                        // C converts straight to int here: a number that does not fit gives the lowest int, whose last byte is NUL.
                        var character = Math.Truncate(context.GetArgument<double>(parameter));
                        formattedValue = (character is >= int.MinValue and <= int.MaxValue ? (char)(byte)(int)character : '\0').ToString();
                        zeroPadding = false;
                        break;
                    case 'i':
                    case 'd':
                    {
                        var integer = LuaNumber.ToInt64(context.GetArgument<double>(parameter));
                        formattedValue =
                            integer == 0 && precision == 0
                                ? ""
                                : integer.ToString(
                                    precision < 0 ? "D" : $"D{precision}",
                                    CultureInfo.InvariantCulture
                                );
                        if (integer >= 0)
                            formattedValue = (plusSign ? "+" : blank ? " " : "") + formattedValue;
                        if (precision >= 0)
                            zeroPadding = false;
                        break;
                    }
                    case 'u':
                    case 'o':
                    case 'x':
                    case 'X':
                    {
                        var integer = LuaNumber.ToUInt64(context.GetArgument<double>(parameter));
                        formattedValue =
                            integer == 0 && precision == 0 ? ""
                            : specifier == 'o' ? Convert.ToString(unchecked((long)integer), 8)
                            : integer.ToString(
                                specifier == 'u' ? "D" : specifier.ToString(),
                                CultureInfo.InvariantCulture
                            );
                        if (precision > formattedValue.Length)
                            formattedValue = formattedValue.PadLeft(precision, '0');
                        if (alternateForm && specifier == 'o' && !formattedValue.StartsWith('0'))
                            formattedValue = "0" + formattedValue;
                        if (alternateForm && integer != 0 && specifier is 'x' or 'X')
                            formattedValue = (specifier == 'x' ? "0x" : "0X") + formattedValue;
                        if (precision >= 0)
                            zeroPadding = false;
                        break;
                    }
                    default:
                        throw new LuaRuntimeException(
                            context.State,
                            $"invalid option '%{specifier}' to 'format'"
                        );
                }

                // Apply width and padding
                if (width > formattedValue.Length)
                {
                    if (leftJustify)
                    {
                        formattedValue = formattedValue.PadRight(width);
                    }
                    else
                    {
                        if (zeroPadding)
                        {
                            var prefix =
                                specifier is not ('c' or 's')
                                && formattedValue.Length > 0
                                && formattedValue[0] is '-' or '+' or ' '
                                    ? 1
                                    : 0;
                            if (
                                specifier is 'x' or 'X'
                                && formattedValue
                                    .AsSpan(prefix)
                                    .StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                            )
                                prefix += 2;
                            formattedValue = formattedValue.Insert(
                                prefix,
                                new string('0', width - formattedValue.Length)
                            );
                        }
                        else
                            formattedValue = formattedValue.PadLeft(width);
                    }
                }

                builder.Append(specifier == 'c' ? UntilNul(formattedValue) : formattedValue);
                context.State.Budget.Spend(4);
            }
            else
            {
                builder.Append(format[i]);
            }
        }

        return new(context.Return(builder.Build()));
    }

    static string UntilNul(string text)
    {
        var end = text.IndexOf('\0');
        return end < 0 ? text : text[..end];
    }

    public ValueTask<int> GMatch(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var s = context.GetStringArgument(0);
        var pattern = context.GetStringArgument(1);
        context.State.Budget.Charge(LuaHeapTracer.NativeClosureSize + 96);

        return new(
            context.Return(
                new CSharpClosure(
                    "gmatch_iterator",
                    [s, pattern, 0],
                    static (context, cancellationToken) =>
                    {
                        var upValues = context.GetCsClosure()!.UpValues;
                        var s = upValues[0].Read<string>();
                        var pattern = upValues[1].Read<string>();
                        var start = upValues[2].Read<int>();

                        MatchState matchState = new(context.State, s, pattern);
                        var captures = matchState.Captures;

                        // Include the end position so patterns can match an empty string there.
                        for (var sIdx = start; sIdx <= s.Length; sIdx++)
                        {
                            // Reset match state for each attempt
                            matchState.Level = 0;
                            matchState.MatchDepth = MatchState.MaxCalls;

                            var res = matchState.Match(sIdx, 0);

                            if (res >= 0)
                            {
                                // If no captures were made, create one for the whole match
                                if (matchState.Level == 0)
                                {
                                    captures[0].Init = sIdx;
                                    captures[0].Len = res - sIdx;
                                    matchState.Level = 1;
                                }

                                var resultLength = matchState.Level;
                                var buffer = context.GetReturnBuffer(resultLength);
                                for (var i = 0; i < matchState.Level; i++)
                                {
                                    buffer[i] = matchState.GetCapture(i);
                                }

                                // Update start index for next iteration
                                // Handle empty matches by advancing at least 1 position
                                upValues[2] = res > sIdx ? res : sIdx + 1;
                                return new(resultLength);
                            }
                        }

                        return new(context.Return());
                    }
                )
            )
        );
    }

    static void AppendReplacement(
        LuaTextBuilder builder,
        string replacement,
        string source,
        int matchStart,
        int matchEnd,
        MatchState matchState
    )
    {
        for (var i = 0; i < replacement.Length; i++)
        {
            var c = replacement[i];
            if (c != '%')
            {
                builder.Append(c);
                continue;
            }

            i++;
            var next = i < replacement.Length ? replacement[i] : '\0';
            if (next is < '0' or > '9')
            {
                builder.Append(next);
            }
            else if (next == '0')
            {
                builder.Append(source, matchStart, matchEnd - matchStart);
            }
            else
            {
                var index = next - '1';
                if (index >= matchState.Level)
                {
                    throw new LuaRuntimeException(matchState.State, "invalid capture index");
                }

                var capture = matchState.Captures[index];
                if (capture.IsUnfinished)
                {
                    throw new LuaRuntimeException(matchState.State, "unfinished capture");
                }

                if (capture.IsPosition)
                {
                    builder.Append((capture.Init + 1).ToString(CultureInfo.InvariantCulture)); // 1-based position
                }
                else
                {
                    builder.Append(source, capture.Init, capture.Len);
                }
            }
        }
    }

    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> GSub(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var s = context.GetStringArgument(0);
        var pattern = context.GetStringArgument(1);
        var repl = context.GetArgumentOrDefault(2);
        if (
            repl.Type
            is not (
                LuaValueType.String
                or LuaValueType.Number
                or LuaValueType.Table
                or LuaValueType.Function
            )
        )
            LuaRuntimeException.BadArgument(context.State, 3, "string/function/table expected");
        var n = context.GetIntegerArgument(3, int.MaxValue);
        if (n <= 0)
            return context.Return(s, 0);

        context.State.NonYieldableCallCount++;
        try
        {
            MatchState matchState = new(context.State, s, pattern);
            var captures = matchState.Captures;

            using LuaTextBuilder builder = new(context.State.Budget, 16);
            // Set up the scan before the first match.
            context.State.Budget.SpendLength(pattern.Length);
            var replacementText =
                repl.Type == LuaValueType.String ? repl.UnsafeReadString()
                : repl.Type == LuaValueType.Number
                    ? repl.ToLuaString(context.State.Platform.NumberFormat)
                : null;
            context.State.Budget.SpendLength(replacementText?.Length ?? 0);
            var hasEscapes = replacementText != null && replacementText.Contains('%');
            var lastIndex = 0;
            var replaceCount = 0;

            // Check for anchor at start
            var anchor = pattern.Length > 0 && pattern[0] == '^';
            var sIdx = 0;

            // Include the end position so patterns can match an empty string there.
            while (sIdx <= s.Length && replaceCount < n)
            {
                // Reset match state for each attempt
                matchState.Level = 0;
                Debug.Assert(matchState.MatchDepth == MatchState.MaxCalls);

                // Always start pattern from beginning (0 or 1 if anchored)
                var pIdx = anchor ? 1 : 0;
                var res = matchState.Match(sIdx, pIdx);

                if (res >= 0)
                {
                    // Found a match
                    builder.Append(s.AsSpan()[lastIndex..sIdx]);

                    // If no captures were made, create one for the whole match
                    if (matchState.Level == 0)
                    {
                        captures[0].Init = sIdx;
                        captures[0].Len = res - sIdx;
                        matchState.Level = 1;
                    }

                    LuaValue result;
                    if (replacementText != null)
                    {
                        if (hasEscapes)
                            AppendReplacement(builder, replacementText, s, sIdx, res, matchState);
                        else
                            builder.Append(replacementText);
                        result = LuaValue.Nil;
                    }
                    else if (repl.TryRead<LuaTable>(out var table))
                    {
                        var key = matchState.GetCapture(0);

                        if (!table.TryGetValue(key, out result) && table.Metatable != null)
                        {
                            result = await LuaVirtualMachine.ExecuteGetTableSlowPath(
                                context.State,
                                table,
                                key,
                                cancellationToken
                            );
                        }
                    }
                    else
                    {
                        var func = repl.UnsafeRead<LuaFunction>();
                        // Function call with captures as arguments
                        var stack = context.State.Stack;

                        for (var k = 0; k < matchState.Level; k++)
                        {
                            stack.Push(matchState.GetCapture(k));
                        }
                        var retCount = await context.State.RunCoreAsync(
                            func,
                            matchState.Level,
                            stack.Count - matchState.Level,
                            cancellationToken
                        );
                        using var results = context.State.ReadStack(retCount);
                        result = results.Count > 0 ? results[0] : LuaValue.Nil;
                    }
                    // Handle replacement result
                    if (replacementText != null) { }
                    else if (result.TryRead<string>(out var rs))
                    {
                        builder.Append(rs);
                    }
                    else if (result.TryRead<double>(out var rd))
                    {
                        AppendNumber(builder, rd, context.State.Platform.NumberFormat);
                    }
                    else if (!result.ToBoolean())
                    {
                        // False or nil means don't replace
                        builder.Append(s.AsSpan(sIdx, res - sIdx));
                    }
                    else
                    {
                        throw new LuaRuntimeException(
                            context.State,
                            $"invalid replacement value (a {result.TypeToString()})"
                        );
                    }

                    replaceCount++;
                    lastIndex = res;

                    // If empty match, advance by 1 to avoid infinite loop
                    if (res == sIdx)
                    {
                        if (sIdx < s.Length)
                        {
                            builder.Append(s[sIdx]);
                            lastIndex = sIdx + 1;
                        }

                        sIdx++;
                    }
                    else
                    {
                        sIdx = res;
                    }

                    // Anchored patterns only match once at the start of the string
                    if (anchor)
                    {
                        break;
                    }
                }
                else
                {
                    // No match at this position
                    if (anchor)
                    {
                        // Anchored pattern only tries at start
                        break;
                    }

                    sIdx++;
                }
            }

            // Append remaining part of string
            if (lastIndex < s.Length)
            {
                builder.Append(s.AsSpan()[lastIndex..]);
            }

            return context.Return(builder.Build(), replaceCount);
        }
        finally
        {
            context.State.NonYieldableCallCount--;
        }
    }

    public ValueTask<int> Len(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var s = context.GetStringArgument(0);
        return new(context.Return(s.Length));
    }

    public ValueTask<int> Lower(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var s = context.GetStringArgument(0);
        context.State.Budget.ChargeString(s.Length);
        return new(
            context.Return(
                context.State.Platform.StringMode == LuaStringMode.Bytes
                    ? StringHelper.ToLowerAscii(s)
                    : s.ToLower()
            )
        );
    }

    public ValueTask<int> Match(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        return FindAux(context, false);
    }

    public ValueTask<int> FindAux(LuaFunctionExecutionContext context, bool find)
    {
        var s = context.GetStringArgument(0);
        var pattern = context.GetStringArgument(1);
        var init = context.HasArgument(2) ? ReadStringIndex(context, 2) : 1;
        var offset = Math.Clamp(StringHelper.RelativePosition(init, s.Length) - 1, 0, s.Length);

        // Looking for special characters and compiling a class both read the pattern.
        context.State.Budget.Spend(pattern.Length >> 4);

        // Check for plain search mode (4th parameter = true) or if pattern has no special characters
        if (find && (context.GetArgumentOrDefault(3).ToBoolean() || MatchState.NoSpecials(pattern)))
        {
            return PlainSearch(context, s, pattern, offset);
        }

        return PatternSearch(context, s, pattern, offset, find);
    }

    static ValueTask<int> PlainSearch(
        LuaFunctionExecutionContext context,
        string s,
        string pattern,
        int init
    )
    {
        var index = IndexOf(context.State.Budget, s, pattern, init);
        if (index == -1)
        {
            return new(context.Return(LuaValue.Nil));
        }

        var actualStart = init + index;
        return new(context.Return(actualStart + 1, actualStart + pattern.Length)); // Convert to 1-based
    }

    // The framework's search can take source times pattern steps, so search in pieces.
    static int IndexOf(LuaBudget budget, string s, string pattern, int init)
    {
        if (pattern.Length == 0)
            return 0;
        var positions = Math.Clamp((1 << 22) / pattern.Length, 8, 1 << 18);
        for (var start = init; start <= s.Length - pattern.Length; start += positions)
        {
            var length = Math.Min(positions + pattern.Length - 1, s.Length - start);
            budget.Spend(1 + (length >> 5));
            var index = s.AsSpan(start, length).IndexOf(pattern, StringComparison.Ordinal);
            if (pattern.Length > 64)
                budget.Spend(((long)positions * pattern.Length) >> 8);
            if (index >= 0)
                return start - init + index;
        }
        return -1;
    }

    static ValueTask<int> PatternSearch(
        LuaFunctionExecutionContext context,
        string s,
        string pattern,
        int init,
        bool find
    )
    {
        MatchState matchState = new(context.State, s, pattern);
        var captures = matchState.Captures;

        // Check for anchor at start
        var anchor = pattern.Length > 0 && pattern[0] == '^';
        var pIdx = anchor ? 1 : 0;

        // Include the end position so patterns can match an empty string there.
        for (var sIdx = init; sIdx <= s.Length; sIdx++)
        {
            // Reset match state for each attempt
            matchState.Level = 0;
            matchState.MatchDepth = MatchState.MaxCalls;

            var res = matchState.Match(sIdx, pIdx);

            if (res >= 0)
            {
                // If no captures were made for string.match, create one for the whole match
                if (!find && matchState.Level == 0)
                {
                    captures[0].Init = sIdx;
                    captures[0].Len = res - sIdx;
                    matchState.Level = 1;
                }

                var resultLength = matchState.Level + (find ? 2 : 0);
                var buffer = context.GetReturnBuffer(resultLength);

                if (find)
                {
                    // Return start and end positions for string.find
                    buffer[0] = sIdx + 1; // Convert to 1-based index
                    buffer[1] = res; // Convert to 1-based index
                    buffer = buffer[2..];
                }

                // Return captures
                for (var i = 0; i < matchState.Level; i++)
                {
                    buffer[i] = matchState.GetCapture(i);
                }

                return new(resultLength);
            }

            // For anchored patterns, only try once
            if (anchor)
            {
                break;
            }
        }

        return new(context.Return(LuaValue.Nil));
    }

    public ValueTask<int> Rep(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var s = context.GetStringArgument(0);
        var n = context.GetIntegerArgument(1);
        if (n <= 0 || s.Length == 0)
            return new(context.Return(""));
        if (n == 1)
            return new(context.Return(s));

        var length = (long)s.Length * n;
        if (length > Array.MaxLength)
            throw new LuaRuntimeException(context.State, "resulting string too large");

        context.State.Budget.ChargeString(length);
        var result = string.Create(
            (int)length,
            s,
            static (destination, source) =>
            {
                source.AsSpan().CopyTo(destination);
                var written = source.Length;
                // Copy the initialized prefix to double the number of repetitions.
                while (written < destination.Length)
                {
                    var count = Math.Min(written, destination.Length - written);
                    destination[..count].CopyTo(destination[written..]);
                    written += count;
                }
            }
        );
        return new(context.Return(result));
    }

    public ValueTask<int> Reverse(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var s = context.GetStringArgument(0);
        context.State.Budget.ChargeString(s.Length);
        var result =
            s.Length <= 1
                ? s
                : string.Create(
                    s.Length,
                    s,
                    static (destination, source) =>
                    {
                        source.AsSpan().CopyTo(destination);
                        destination.Reverse();
                    }
                );
        return new(context.Return(result));
    }

    public ValueTask<int> Sub(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var s = context.GetStringArgument(0);
        var i = ReadStringIndex(context, 1);
        var j = context.HasArgument(2) ? ReadStringIndex(context, 2) : -1;

        var slice = StringHelper.Slice(s, i, j);
        context.State.Budget.ChargeString(slice.Length);
        return new(context.Return(slice.Length == s.Length ? s : slice.ToString()));
    }

    public ValueTask<int> Upper(
        LuaFunctionExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var s = context.GetStringArgument(0);
        context.State.Budget.ChargeString(s.Length);
        return new(
            context.Return(
                context.State.Platform.StringMode == LuaStringMode.Bytes
                    ? StringHelper.ToUpperAscii(s)
                    : s.ToUpper()
            )
        );
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int ReadStringIndex(in LuaFunctionExecutionContext context, int index)
    {
        // No string is longer than Int32 can count, so saturate.
        var position = LuaNumber.ToInt64(context.GetArgument<double>(index));
        return (int)Math.Clamp(position, int.MinValue + 1, int.MaxValue);
    }

    static void AppendNumber(LuaTextBuilder builder, double value, LuaNumberFormat format)
    {
        Span<char> buffer = stackalloc char[32];
        NumberFormatter.TryFormat(value, buffer, out var written, format);
        builder.Append(buffer[..written]);
    }

    static string FormatFloat(
        double value,
        char specifier,
        int precision,
        bool alternateForm,
        LuaNumberFormat numberFormat
    )
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return NumberFormatter.FormatSpecial(value, numberFormat, specifier is 'E' or 'G');
        }
        var general = specifier is 'g' or 'G';
        precision =
            precision < 0 ? 6
            : general ? Math.Max(1, precision)
            : precision;
        var text = value.ToString($"{specifier}{precision}", CultureInfo.InvariantCulture);
        var exponent = text.AsSpan().IndexOfAny('e', 'E');
        // .NET's scientific format has three exponent digits; C requires at least two.
        if (exponent >= 0 && text.Length - exponent == 5 && text[exponent + 2] == '0')
            text = text.Remove(exponent + 2, 1);
        if (!alternateForm)
            return text;
        var end = exponent < 0 ? text.Length : exponent;
        if (text.AsSpan(0, end).IndexOf('.') < 0)
        {
            text = text.Insert(end, ".");
            end++;
        }
        if (general)
        {
            var significant = 0;
            for (var j = 0; j < end; j++)
                if (text[j] is >= '0' and <= '9' && (text[j] != '0' || significant > 0))
                    significant++;
            if (significant == 0)
                significant = 1;
            if (precision > significant)
                text = text.Insert(end, new string('0', precision - significant));
        }
        return text;
    }

    static int ReadFormatDigits(LuaState state, string format, ref int index)
    {
        var start = index;
        var value = 0;
        while (index < format.Length && format[index] is >= '0' and <= '9')
        {
            if (index - start == 2)
                throw new LuaRuntimeException(
                    state,
                    "invalid format (width or precision too long)"
                );
            value = value * 10 + format[index++] - '0';
        }
        return value;
    }
}
