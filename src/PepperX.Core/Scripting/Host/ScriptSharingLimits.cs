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

        /// <summary>Bytes of all elements of <c>ARGV</c>.</summary>
        internal const int MaxArgumentBytes = 64 * 1024;

        /// <summary>Calls of commands; one in a loop counts for every round.</summary>
        internal const int MaxCalls = 512;

        /// <summary>Calls of commands whose time grows with the size of a value.</summary>
        internal const int MaxLargeCalls = 8;

        /// <summary>Calls of functions, and concatenations, whose time grows with the length of a text.</summary>
        internal const int MaxLargeFunctions = 16;

        /// <summary>Bytes that the declared keys hold together, for a script with such a command.</summary>
        internal const long MaxValueBytes = 1024 * 1024;

        /// <summary>Members that the declared keys hold together, for a script with such a command.</summary>
        internal const long MaxMembers = 2000;

        #endregion

        #region Internal-Methods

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
            foreach (byte[] argument in arguments) bytes += argument.Length;
            return bytes > MaxArgumentBytes ? "its arguments have more than " + MaxArgumentBytes + " bytes" : null;
        }

        #endregion
    }
}
