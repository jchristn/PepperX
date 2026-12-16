namespace PepperX.Core.Scripting.Libraries
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Scripting.Lua;
    using PepperX.Core.Scripting.Lua.Runtime;

    /// <summary>
    /// The Lua library <c>cjson</c>: converts values to and from JSON.
    /// </summary>
    internal static class CjsonLibrary
    {
        #region Internal-Members

        /// <summary>The value <c>cjson.null</c>. It is the same in every instance and every state.</summary>
        internal static readonly LuaValue Null = LuaValue.FromObject(new object());

        /// <summary>Field of a metatable that makes a table an array.</summary>
        internal const string ArrayMarker = "__is_cjson_array";

        #endregion

        #region Private-Members

        private const string _RegistryKey = "cjson";

        // The options object and the delegates of one instance, and the closures around them.
        private const int _FunctionCount = 11;
        private const int _InstanceSize = 64 + (_FunctionCount * (LuaHeapTracer.ClosureSize + LuaHeapTracer.ValueSize));

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Create the library table for the globals.
        /// </summary>
        /// <param name="state">Lua state.</param>
        /// <returns>Library table.</returns>
        internal static LuaTable Open(LuaState state)
        {
            LuaValue options = LuaValue.FromObject(new CjsonOptions());
            state.GlobalState.Registry[_RegistryKey] = options;
            return CreateInstance(state, options);
        }

        /// <summary>
        /// Give the options of the global instance their defaults.
        /// </summary>
        /// <param name="state">Lua state.</param>
        internal static void Reset(LuaState state)
        {
            if (state.GlobalState.Registry[_RegistryKey].TryRead(out CjsonOptions options)) options.Reset();
        }

        #endregion

        #region Private-Methods

        private static LuaTable CreateInstance(LuaState state, LuaValue options)
        {
            state.Budget.Charge(_InstanceSize);
            LuaTable library = new LuaTable(0, _FunctionCount + 3, state.Budget);
            Add(library, options, "encode", static (context, token) => EncodeAsync(context, token));
            Add(library, options, "decode", static (context, _) => Decode(context));
            Add(library, options, "encode_sparse_array", static (context, _) => EncodeSparseArray(context));
            Add(library, options, "encode_max_depth", static (context, _) => EncodeMaxDepth(context));
            Add(library, options, "decode_max_depth", static (context, _) => DecodeMaxDepth(context));
            Add(library, options, "encode_number_precision", static (context, _) => EncodeNumberPrecision(context));
            Add(library, options, "encode_keep_buffer", static (context, _) => EncodeKeepBuffer(context));
            Add(library, options, "encode_invalid_numbers", static (context, _) => EncodeInvalidNumbers(context));
            Add(library, options, "decode_invalid_numbers", static (context, _) => DecodeInvalidNumbers(context));
            Add(library, options, "decode_array_with_array_mt", static (context, _) => DecodeArrayWithMetatable(context));
            Add(library, options, "new", static (context, _) => new ValueTask<int>(context.Return(CreateInstance(context.State, LuaValue.FromObject(new CjsonOptions())))));
            library["null"] = Null;
            library["_NAME"] = "cjson";
            library["_VERSION"] = "2.1.0";
            return library;
        }

        private static void Add(LuaTable library, LuaValue options, string name, Func<LuaFunctionExecutionContext, CancellationToken, ValueTask<int>> function)
        {
            library[name] = new CSharpClosure(name, new LuaValue[] { options }, function);
        }

        private static CjsonOptions GetOptions(LuaFunctionExecutionContext context)
        {
            return context.GetCsClosure()!.UpValues[0].Read<CjsonOptions>();
        }

        private static void RequireOneArgument(LuaFunctionExecutionContext context)
        {
            if (context.ArgumentCount != 1) LuaRuntimeException.BadArgument(context.State, 1, "expected 1 argument");
        }

        private static async ValueTask<int> EncodeAsync(LuaFunctionExecutionContext context, CancellationToken token)
        {
            RequireOneArgument(context);
            LuaState state = context.State;
            using (CjsonEncoder encoder = new CjsonEncoder(state, GetOptions(context), context.Arguments[0]))
            {
                while (!encoder.Run())
                {
                    // The metatable has a metatable of its own, which can be a function of the script.
                    state.NonYieldableCallCount++;
                    try
                    {
                        LuaValue marker = await state.GetTableAsync(encoder.PendingMetatable, ArrayMarker, token).ConfigureAwait(false);
                        encoder.Resume(marker.ToBoolean());
                    }
                    finally
                    {
                        state.NonYieldableCallCount--;
                    }
                }
                return context.Return(encoder.Build());
            }
        }

        private static ValueTask<int> Decode(LuaFunctionExecutionContext context)
        {
            RequireOneArgument(context);
            string text = context.GetStringArgument(0);
            using (CjsonDecoder decoder = new CjsonDecoder(context.State, GetOptions(context), text))
            {
                return new ValueTask<int>(context.Return(decoder.Decode()));
            }
        }

        private static ValueTask<int> EncodeSparseArray(LuaFunctionExecutionContext context)
        {
            CjsonOptions options = GetOptions(context);
            LimitArguments(context, 3);
            options.ConvertSparseArrays = GetSwitch(context, options.ConvertSparseArrays);
            options.SparseRatio = GetInteger(context, 1, options.SparseRatio, 0, Int32.MaxValue);
            options.SparseSafe = GetInteger(context, 2, options.SparseSafe, 0, Int32.MaxValue);
            return new ValueTask<int>(context.Return(options.ConvertSparseArrays, (double)options.SparseRatio, (double)options.SparseSafe));
        }

        private static ValueTask<int> EncodeMaxDepth(LuaFunctionExecutionContext context)
        {
            CjsonOptions options = GetOptions(context);
            LimitArguments(context, 1);
            options.EncodeMaxDepth = GetInteger(context, 0, options.EncodeMaxDepth, 1, Int32.MaxValue);
            return new ValueTask<int>(context.Return((double)options.EncodeMaxDepth));
        }

        private static ValueTask<int> DecodeMaxDepth(LuaFunctionExecutionContext context)
        {
            CjsonOptions options = GetOptions(context);
            LimitArguments(context, 1);
            options.DecodeMaxDepth = GetInteger(context, 0, options.DecodeMaxDepth, 1, Int32.MaxValue);
            return new ValueTask<int>(context.Return((double)options.DecodeMaxDepth));
        }

        private static ValueTask<int> EncodeNumberPrecision(LuaFunctionExecutionContext context)
        {
            CjsonOptions options = GetOptions(context);
            LimitArguments(context, 1);
            options.NumberPrecision = GetInteger(context, 0, options.NumberPrecision, 1, 14);
            return new ValueTask<int>(context.Return((double)options.NumberPrecision));
        }

        private static ValueTask<int> EncodeKeepBuffer(LuaFunctionExecutionContext context)
        {
            CjsonOptions options = GetOptions(context);
            LimitArguments(context, 1);
            options.KeepBuffer = GetSwitch(context, options.KeepBuffer);
            return new ValueTask<int>(context.Return(options.KeepBuffer));
        }

        private static ValueTask<int> EncodeInvalidNumbers(LuaFunctionExecutionContext context)
        {
            CjsonOptions options = GetOptions(context);
            LimitArguments(context, 1);
            if (context.HasArgument(0) && context.Arguments[0].TryReadString(out string text) && text == "null")
                options.EncodeInvalidNumbers = CjsonInvalidNumbersEnum.Null;
            else if (context.HasArgument(0))
                options.EncodeInvalidNumbers = GetSwitch(context, false) ? CjsonInvalidNumbersEnum.On : CjsonInvalidNumbersEnum.Off;
            LuaValue result = options.EncodeInvalidNumbers == CjsonInvalidNumbersEnum.Null ? "null" : options.EncodeInvalidNumbers == CjsonInvalidNumbersEnum.On;
            return new ValueTask<int>(context.Return(result));
        }

        private static ValueTask<int> DecodeInvalidNumbers(LuaFunctionExecutionContext context)
        {
            CjsonOptions options = GetOptions(context);
            LimitArguments(context, 1);
            options.DecodeInvalidNumbers = GetSwitch(context, options.DecodeInvalidNumbers);
            return new ValueTask<int>(context.Return(options.DecodeInvalidNumbers));
        }

        private static ValueTask<int> DecodeArrayWithMetatable(LuaFunctionExecutionContext context)
        {
            CjsonOptions options = GetOptions(context);
            LimitArguments(context, 1);
            options.DecodeArrayWithMetatable = GetSwitch(context, options.DecodeArrayWithMetatable);
            return new ValueTask<int>(context.Return(options.DecodeArrayWithMetatable));
        }

        private static void LimitArguments(LuaFunctionExecutionContext context, int maximum)
        {
            if (context.ArgumentCount > maximum) LuaRuntimeException.BadArgument(context.State, maximum + 1, "found too many arguments");
        }

        // The first argument as a boolean, or "on" or "off". Nil leaves the option alone.
        private static bool GetSwitch(LuaFunctionExecutionContext context, bool current)
        {
            if (!context.HasArgument(0)) return current;
            if (context.Arguments[0].TryReadBool(out bool flag)) return flag;
            string text = context.GetStringArgument(0);
            if (text == "on") return true;
            if (text != "off") LuaRuntimeException.BadArgument(context.State, 1, "invalid option '" + text + "'");
            return false;
        }

        private static int GetInteger(LuaFunctionExecutionContext context, int index, int current, int minimum, int maximum)
        {
            if (!context.HasArgument(index)) return current;
            // Redis keeps the low 32 bits, so infinity and NaN become 0.
            int value = unchecked((int)LibraryHelper.GetInt64(context, index));
            // Redis names the first argument whichever one is out of range.
            if (value < minimum || value > maximum) LuaRuntimeException.BadArgument(context.State, 1, "expected integer between " + minimum + " and " + maximum);
            return value;
        }

        #endregion
    }
}
