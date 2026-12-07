namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Argument helpers shared by the probabilistic parsers, mirroring the RedisModule and RMUtil calls RedisBloom
    /// uses.
    /// </summary>
    internal static class SketchArgs
    {
        #region Internal-Methods

        /// <summary>
        /// <c>RMUtil_ArgIndex</c>: the first argument at or after <paramref name="start"/> equal to the token
        /// ignoring case, or -1.
        /// </summary>
        internal static int ArgIndex(CommandArguments args, string token, int start)
        {
            for (int i = start; i < args.Count; i++)
            {
                if (args.Is(i, token)) return i;
            }
            return -1;
        }

        /// <summary>
        /// <c>RedisModule_StringToLongLong</c>.
        /// </summary>
        internal static bool TryLong(CommandArguments args, int index, out long value)
        {
            return CommandArguments.TryParseLong(args.Span(index), out value);
        }

        /// <summary>
        /// <c>RedisModule_StringToDouble</c>.
        /// </summary>
        internal static bool TryDouble(CommandArguments args, int index, out double value)
        {
            return RedisDouble.TryParseStrict(args.Span(index), out value);
        }

        /// <summary>
        /// <c>RedisModule_WrongArity</c>.
        /// </summary>
        internal static CommandException WrongArity(DataTypeCommandSpec spec)
        {
            return new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
        }

        /// <summary>
        /// The first byte of an argument lower-cased (0 for an empty argument), as <c>tolower(*argstr)</c>.
        /// </summary>
        internal static int LowerAt(CommandArguments args, int index, int position)
        {
            ReadOnlySpan<byte> s = args.Span(index);
            if (position >= s.Length) return 0;
            int c = s[position];
            if (c >= 'A' && c <= 'Z') c += 32;
            return c;
        }

        #endregion
    }
}
