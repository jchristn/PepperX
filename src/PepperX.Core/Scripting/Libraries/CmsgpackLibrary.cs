namespace PepperX.Core.Scripting.Libraries
{
    using System.Threading.Tasks;
    using PepperX.Core.Scripting.Lua;

    /// <summary>
    /// The Lua library <c>cmsgpack</c>: converts values to and from MessagePack.
    /// </summary>
    internal static class CmsgpackLibrary
    {
        #region Private-Members

        private const int _MaxPackArguments = LibraryHelper.MaxStackSlots / 2;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Create the library table.
        /// </summary>
        /// <param name="state">Lua state.</param>
        /// <returns>Library table.</returns>
        internal static LuaTable Open(LuaState state)
        {
            LuaTable library = new LuaTable(0, 8, state.Budget);
            LibraryHelper.Add(library, "pack", static (context, _) => Pack(context));
            LibraryHelper.Add(library, "unpack", static (context, _) => Unpack(context, 0, 0, context.ArgumentCount));
            LibraryHelper.Add(library, "unpack_one", static (context, _) => UnpackOne(context));
            LibraryHelper.Add(library, "unpack_limit", static (context, _) => UnpackLimit(context));
            library["_NAME"] = "cmsgpack";
            library["_VERSION"] = "lua-cmsgpack 0.4.0";
            library["_COPYRIGHT"] = "Copyright (C) 2012, Salvatore Sanfilippo";
            library["_DESCRIPTION"] = "MessagePack C implementation for Lua";
            return library;
        }

        #endregion

        #region Private-Methods

        private static ValueTask<int> Pack(LuaFunctionExecutionContext context)
        {
            LuaState state = context.State;
            if (context.ArgumentCount == 0) LuaRuntimeException.BadArgument(state, 0, "MessagePack pack needs input.");
            if (context.ArgumentCount > _MaxPackArguments) LuaRuntimeException.BadArgument(state, 0, "Too many arguments for MessagePack pack.");
            using (LibraryBuffer buffer = new LibraryBuffer(state.Budget))
            {
                CmsgpackEncoder encoder = new CmsgpackEncoder(state.Budget, buffer);
                for (int i = 0; i < context.ArgumentCount; i++) encoder.Write(context.Arguments[i]);
                return new ValueTask<int>(context.Return(buffer.Build()));
            }
        }

        private static ValueTask<int> UnpackOne(LuaFunctionExecutionContext context)
        {
            long offset = context.HasArgument(1) ? LibraryHelper.GetInt64(context, 1) : 0;
            return Unpack(context, 1, offset, 1);
        }

        private static ValueTask<int> UnpackLimit(LuaFunctionExecutionContext context)
        {
            long limit = LibraryHelper.GetInt64(context, 1);
            long offset = context.HasArgument(2) ? LibraryHelper.GetInt64(context, 2) : 0;
            return Unpack(context, limit, offset, 1);
        }

        private static ValueTask<int> Unpack(LuaFunctionExecutionContext context, long limit, long offset, int usedSlots)
        {
            LuaState state = context.State;
            string data = context.GetStringArgument(0);
            // The messages show the low 32 bits of the offset.
            if (offset < 0 || limit < 0) throw new LuaRuntimeException(state, "Invalid request to unpack with offset of " + unchecked((int)offset) + " and limit of " + data.Length + ".");
            if (offset > data.Length) throw new LuaRuntimeException(state, "Start offset " + unchecked((int)offset) + " greater than input length " + data.Length + ".");

            // Without a limit and an offset the function returns every value and no new offset.
            bool all = limit == 0 && offset == 0;
            // The results go to the Lua stack at once, where the budget finds them when it measures the script's memory.
            int first = state.Stack.Count;
            if (!all) state.Stack.Push(LuaValue.Nil);
            using (CmsgpackDecoder decoder = new CmsgpackDecoder(state, data, (int)offset))
            {
                int count = 0;
                while (!decoder.AtEnd && (all || count < limit))
                {
                    state.Stack.Push(decoder.Read(usedSlots + count));
                    count++;
                }
                if (!all)
                {
                    if (usedSlots + count + 1 > LibraryHelper.MaxStackSlots) throw new LuaRuntimeException(state, "stack overflow (in function mp_unpack_full)");
                    state.Stack[first] = (double)(decoder.AtEnd ? -1 : decoder.Position);
                }
            }
            return new ValueTask<int>(context.Return(state.Stack.AsSpan().Slice(first)));
        }

        #endregion
    }
}
