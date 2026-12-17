namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What a script on the shared path may do at most. All containers share the stripes such a script holds, so it must not hold
    /// them much longer than one ordinary command would. A script above a limit runs alone in its container instead. The numbers are
    /// measured: at the limits a script takes about as long as one SMEMBERS of 10,000 members.
    /// </summary>
    internal static class ScriptSharingLimits
    {
        #region Internal-Members

        /// <summary>Declared keys.</summary>
        internal const int MaxKeys = 64;

        /// <summary>Rounds of one loop, and with that elements of <c>ARGV</c> when a loop runs over it.</summary>
        internal const int MaxRounds = 64;

        /// <summary>Elements of <c>ARGV</c> without such a loop.</summary>
        internal const int MaxArguments = 1024;

        /// <summary>Bytes of all elements of <c>KEYS</c> and <c>ARGV</c>.</summary>
        internal const int MaxArgumentBytes = 64 * 1024;

        /// <summary>Calls of commands; one in a loop counts for every round.</summary>
        internal const int MaxCalls = 512;

        /// <summary>Calls of commands whose time grows with the size of a value.</summary>
        internal const int MaxLargeCalls = 8;

        /// <summary>Calls of functions, and concatenations, whose time grows with the length of a text.</summary>
        internal const int MaxLargeFunctions = 16;

        /// <summary>Such calls after the first write, when nothing can stop the script any more.</summary>
        internal const int MaxLateFunctions = 4;

        /// <summary>Tokens of the source; one in a loop counts for every round.</summary>
        internal const int MaxOperations = 32768;

        /// <summary>
        /// Work on texts that is done in one step: comparing two, converting one to a number, passing one to a command. Each can take
        /// time in proportion to the text. One in a loop counts for every round.
        /// </summary>
        internal const int MaxTextWork = 2048;

        /// <summary>Share of one comparison, index, or argument of a command in <see cref="MaxTextWork"/>.</summary>
        internal const int ComparisonWork = 4;

        /// <summary>Share of one conversion to a number.</summary>
        internal const int ConversionWork = 32;

        /// <summary>Share of <c>unpack(KEYS)</c>.</summary>
        internal const int UnpackWork = 128;

        /// <summary>Bytes that the declared keys hold together, for a script that reads whole values.</summary>
        internal const long MaxValueBytes = 256 * 1024;

        /// <summary>Bytes of a hash, list, or set of which a script reads only single elements. One element can be that large.</summary>
        internal const long MaxElementBytes = 8 * 1024 * 1024;

        /// <summary>
        /// Bytes of what the declared keys hold and of the arguments, in a container with search indexes. They read a whole hash again
        /// after each write.
        /// </summary>
        internal const long MaxIndexedBytes = 4 * 1024;

        /// <summary>Writes in such a container.</summary>
        internal const int MaxIndexedWrites = 8;

        /// <summary>Lua memory that a script has used when it writes first. Its texts cannot be longer than that.</summary>
        internal const long MaxMemoryBytes = 1024 * 1024;

        /// <summary>Members that the declared keys hold together, for a script with such a command.</summary>
        internal const long MaxMembers = 2000;

        /// <summary>
        /// How long a script may run before its first write. After that it is stopped, and runs again alone in its container.
        /// </summary>
        internal static readonly TimeSpan MaxDuration = TimeSpan.FromMilliseconds(5);

        #endregion

        #region Internal-Methods

        /// <summary>
        /// How long the texts can be that a script writes, apart from what its keys hold.
        /// </summary>
        /// <param name="code">Script.</param>
        /// <param name="arguments">Elements of <c>ARGV</c>.</param>
        /// <returns>Bytes; the largest number when the script builds texts.</returns>
        internal static long TextBytes(CompiledScript code, IReadOnlyList<byte[]> arguments)
        {
            if (code.BuildsTexts) return Int64.MaxValue;
            long bytes = 0;
            foreach (byte[] argument in arguments) bytes += argument.Length;
            return bytes;
        }

        /// <summary>
        /// Why a script has to run alone with these arguments. The answer depends on nothing else, because a transaction takes its
        /// locks by it.
        /// </summary>
        /// <param name="code">Script.</param>
        /// <param name="keys"><c>KEYS</c>.</param>
        /// <param name="arguments"><c>ARGV</c>.</param>
        /// <returns>The reason, or null when it may share.</returns>
        internal static string? ExclusiveReason(CompiledScript code, IReadOnlyList<byte[]> keys, IReadOnlyList<byte[]> arguments)
        {
            ArgumentNullException.ThrowIfNull(code);
            if (code.ExclusiveReason != null) return code.ExclusiveReason;
            if (keys.Count > MaxKeys) return "it has more than " + MaxKeys + " keys";
            if (code.LoopsOverArguments && arguments.Count > MaxRounds) return "it has a loop over more than " + MaxRounds + " arguments";
            if (arguments.Count > MaxArguments) return "it has more than " + MaxArguments + " arguments";
            long bytes = 0;
            foreach (byte[] key in keys) bytes += key.Length;
            foreach (byte[] argument in arguments) bytes += argument.Length;
            return bytes > MaxArgumentBytes ? "its keys and arguments have more than " + MaxArgumentBytes + " bytes" : null;
        }

        #endregion
    }
}
