namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// The Redis error texts the engines and parsers raise, verbatim as Redis 8.12.1 sends them (without the
    /// leading <c>-</c>). Raise them as <see cref="CommandException"/> (for example
    /// <c>throw new CommandException(RedisErrors.WrongType)</c>), never with ad hoc wording, so RESP replies
    /// and the command endpoints' <c>CommandError</c> bodies match Redis byte for byte (§7). Family-specific
    /// texts that only one parser uses live in that parser.
    /// </summary>
    public static class RedisErrors
    {
        #region Public-Members

        /// <summary>A command against a key of another type.</summary>
        public static string WrongType => "WRONGTYPE Operation against a key holding the wrong kind of value";

        /// <summary>Redis <c>syntax error</c>.</summary>
        public static string Syntax => "ERR syntax error";

        /// <summary>An argument or stored value that is not a 64-bit integer.</summary>
        public static string NotInteger => "ERR value is not an integer or out of range";

        /// <summary>A count that a reply cannot have.</summary>
        public static string ValueOutOfRange => "ERR value is out of range";

        /// <summary>An argument or stored value that is not a valid float.</summary>
        public static string NotFloat => "ERR value is not a valid float";

        /// <summary>A negative or zero value where a positive one is required (<c>getPositiveLongFromObjectOrReply</c>).</summary>
        public static string OutOfRangePositive => "ERR value is out of range, must be positive";

        /// <summary>A missing key where one is required (<c>RENAME</c>, <c>LSET</c>, <c>XSETID</c>, <c>XINFO</c>).</summary>
        public static string NoSuchKey => "ERR no such key";

        /// <summary>An index outside a list (<c>LSET</c>).</summary>
        public static string IndexOutOfRange => "ERR index out of range";

        /// <summary>Integer overflow in <c>INCR</c>, <c>HINCRBY</c>, and the rest.</summary>
        public static string IncrementOverflow => "ERR increment or decrement would overflow";

        /// <summary>A float increment producing NaN or infinity.</summary>
        public static string IncrementNanOrInfinity => "ERR increment would produce NaN or Infinity";

        /// <summary>A hash field that is not an integer (<c>HINCRBY</c>).</summary>
        public static string HashValueNotInteger => "ERR hash value is not an integer";

        /// <summary>A hash field that is not a float (<c>HINCRBYFLOAT</c>).</summary>
        public static string HashValueNotFloat => "ERR hash value is not a float";

        /// <summary>A string growing past the size ceiling (D25).</summary>
        public static string StringTooLong => "ERR string exceeds maximum allowed size (proto-max-bulk-len)";

        /// <summary>A score increment producing NaN (<c>ZADD INCR</c>, <c>ZINCRBY</c>).</summary>
        public static string ScoreNaN => "ERR resulting score is not a number (NaN)";

        /// <summary>A bad score range bound.</summary>
        public static string MinMaxNotFloat => "ERR min or max is not a float";

        /// <summary>A bad lex range bound.</summary>
        public static string MinMaxNotLexRange => "ERR min or max not valid string range item";

        /// <summary>A cursor that is not an unsigned 64-bit integer.</summary>
        public static string InvalidCursor => "ERR invalid cursor";

        /// <summary>A bad stream id argument.</summary>
        public static string InvalidStreamId => StreamId.InvalidIdMessage;

        /// <summary>A bad <c>BITFIELD</c> type.</summary>
        public static string InvalidBitFieldType => "ERR Invalid bitfield type. Use something like i16 u8. Note that u64 is not supported but i64 is.";

        /// <summary>A bad bit offset (<c>SETBIT</c>, <c>GETBIT</c>, <c>BITFIELD</c>).</summary>
        public static string BitOffsetOutOfRange => "ERR bit offset is not an integer or out of range";

        /// <summary>A <c>SETBIT</c> value other than 0 or 1.</summary>
        public static string BitValueOutOfRange => "ERR bit is not an integer or out of range";

        /// <summary>A string that is not a valid HyperLogLog.</summary>
        public static string NotHyperLogLog => "WRONGTYPE Key is not a valid HyperLogLog string value.";

        /// <summary>A HyperLogLog whose registers are corrupt.</summary>
        public static string CorruptHyperLogLog => "INVALIDOBJ Corrupted HLL object detected";

        /// <summary><c>COPY</c> or <c>MOVE</c> onto itself.</summary>
        public static string SameObject => "ERR source and destination objects are the same";

        /// <summary><c>COPY</c> of a module value whose type has no copy callback in Redis (vector sets and the
        /// RedisBloom types: Bloom, Cuckoo, Count-min, Top-K, and t-digest).</summary>
        public static string ModuleCopyNotSupported => "ERR not supported for this module key";

        /// <summary>A database index that is not mapped (<c>COPY ... DB</c>, <c>MOVE</c>).</summary>
        public static string DatabaseIndexOutOfRange => "ERR DB index is out of range";

        /// <summary>Memory-mode admission failure (raised as <see cref="InsufficientStorageException"/>; RESP sends this text).</summary>
        public static string OutOfMemory => "OOM command not allowed when used memory > 'maxmemory'.";

        /// <summary>A command that waited too long for a container a script holds (<see cref="ScriptBusyException"/>).</summary>
        public static string ScriptBusy => "BUSY Redis is busy running a script. You can only call SCRIPT KILL or SHUTDOWN NOSAVE.";

        /// <summary>The same for a container that a function holds.</summary>
        public static string FunctionBusy => "BUSY Redis is busy running a script. You can only call FUNCTION KILL or SHUTDOWN NOSAVE.";

        /// <summary>A command that waited too long for a lock that a script in another database holds. <c>SCRIPT KILL</c> would not
        /// reach that script from here.</summary>
        public static string ScriptBusyElsewhere => "BUSY Redis is busy running a script in another database. Try again later.";

        /// <summary>A write command in a read-only script.</summary>
        public static string WriteInReadOnlyScript => "ERR Write commands are not allowed from read-only scripts.";

        /// <summary>A blocking timeout that is not a number.</summary>
        public static string TimeoutNotFloat => "ERR timeout is not a float or out of range";

        /// <summary>A negative blocking timeout.</summary>
        public static string TimeoutNegative => "ERR timeout is negative";

        /// <summary>A <c>numkeys</c> of zero or less (<c>LMPOP</c>, <c>ZMPOP</c>, <c>ZUNION</c>, <c>SINTERCARD</c>, and the rest).</summary>
        public static string NumKeysNotPositive => "ERR numkeys should be greater than 0";

        /// <summary>A <c>numkeys</c> larger than the arguments that follow.</summary>
        public static string NumKeysTooLarge => "ERR Number of keys can't be greater than number of args";

        /// <summary><c>OBJECT FREQ</c> without an LFU policy.</summary>
        public static string FrequencyWithoutLfu => "ERR An LFU maxmemory policy is not selected, access frequency not tracked. Please note that when switching between policies at runtime LRU and LFU data will take some time to adjust.";

        /// <summary><c>OBJECT IDLETIME</c> under an LFU policy.</summary>
        public static string IdleTimeWithLfu => "ERR An LFU maxmemory policy is selected, idle time not tracked. Please note that when switching between policies at runtime LRU and LFU data will take some time to adjust.";

        /// <summary>The <c>XGROUP</c> error for a missing stream.</summary>
        public static string GroupKeyMissing => "ERR The XGROUP subcommand requires the key to exist. Note that for CREATE you may want to use the MKSTREAM option to create an empty stream automatically.";

        /// <summary>A consumer group that already exists.</summary>
        public static string BusyGroup => "BUSYGROUP Consumer Group name already exists";

        #endregion

        #region Public-Methods

        /// <summary>
        /// <c>ERR wrong number of arguments for '&lt;command&gt;' command</c>, with Redis's lowercase full
        /// command name (<c>xgroup|create</c> for a subcommand).
        /// </summary>
        /// <param name="fullName">Command name, any case.</param>
        /// <returns>Message.</returns>
        public static string WrongArgumentCount(string fullName)
        {
            return "ERR wrong number of arguments for '" + fullName.ToLowerInvariant() + "' command";
        }

        /// <summary>
        /// <c>ERR key exceeds Storage.MaxKeyBytes (&lt;n&gt; bytes) in Durable mode</c>: a Durable command that would
        /// create or rename a key longer than <c>Storage.MaxKeyBytes</c> in codec bytes (M24-05).
        /// </summary>
        /// <param name="maxKeyBytes">The limit in bytes.</param>
        /// <returns>Message.</returns>
        public static string KeyTooLongDurable(int maxKeyBytes)
        {
            return "ERR key exceeds Storage.MaxKeyBytes (" + maxKeyBytes.ToString(System.Globalization.CultureInfo.InvariantCulture) + " bytes) in Durable mode";
        }

        /// <summary>
        /// <c>ERR invalid expire time in '&lt;command&gt;' command</c>.
        /// </summary>
        /// <param name="command">Command name, any case.</param>
        /// <returns>Message.</returns>
        public static string InvalidExpireTime(string command)
        {
            return "ERR invalid expire time in '" + command.ToLowerInvariant() + "' command";
        }

        /// <summary>
        /// <c>ERR unknown subcommand '&lt;sub&gt;'. Try &lt;COMMAND&gt; HELP.</c>
        /// </summary>
        /// <param name="subcommand">Subcommand as given.</param>
        /// <param name="command">Parent command.</param>
        /// <returns>Message.</returns>
        public static string UnknownSubcommand(string subcommand, string command)
        {
            return "ERR unknown subcommand '" + Truncate(subcommand, 128) + "'. Try " + command.ToUpperInvariant() + " HELP.";
        }

        /// <summary>
        /// Redis's unknown-command text: <c>ERR unknown command 'x', with args beginning with: 'a' 'b' </c>
        /// (each argument quoted and followed by a space; at most 128 bytes of each). With no arguments the text ends after the name.
        /// </summary>
        /// <param name="name">Command name as given.</param>
        /// <param name="args">Arguments after the name.</param>
        /// <returns>Message.</returns>
        public static string UnknownCommand(string name, IReadOnlyList<string> args)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("ERR unknown command '").Append(Truncate(name, 128)).Append('\'');
            if (args == null || args.Count == 0) return sb.ToString();
            sb.Append(", with args beginning with: ");
            if (args != null)
            {
                foreach (string a in args)
                {
                    if (sb.Length >= 128) break;
                    sb.Append('\'').Append(Truncate(a, 128 - sb.Length)).Append("' ");
                }
            }
            return sb.ToString();
        }

        /// <summary>
        /// <c>NOGROUP No such key '&lt;key&gt;' or consumer group '&lt;group&gt;' in XREADGROUP with GROUP option</c>.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="group">Group name.</param>
        /// <returns>Message.</returns>
        public static string NoGroupForRead(string key, string group)
        {
            return "NOGROUP No such key '" + CString(key) + "' or consumer group '" + CString(group) + "' in XREADGROUP with GROUP option";
        }

        /// <summary>
        /// <c>NOGROUP No such key '&lt;key&gt;' or consumer group '&lt;group&gt;'</c> (<c>XPENDING</c>, <c>XCLAIM</c>, <c>XAUTOCLAIM</c>).
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="group">Group name.</param>
        /// <returns>Message.</returns>
        public static string NoGroupOrKey(string key, string group)
        {
            return "NOGROUP No such key '" + CString(key) + "' or consumer group '" + CString(group) + "'";
        }

        /// <summary>
        /// <c>NOGROUP No such consumer group '&lt;group&gt;' for key name '&lt;key&gt;'</c> (<c>XGROUP</c>, <c>XINFO CONSUMERS</c>).
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="group">Group name.</param>
        /// <returns>Message.</returns>
        public static string NoGroupForKey(string key, string group)
        {
            return "NOGROUP No such consumer group '" + CString(group) + "' for key name '" + CString(key) + "'";
        }

        /// <summary>
        /// A name as Redis formats it with <c>%s</c>: up to its first NUL.
        /// </summary>
        /// <param name="name">Name (a key or a group).</param>
        /// <returns>The name up to its first NUL.</returns>
        public static string CString(string name)
        {
            if (name == null) return String.Empty;
            int nul = name.IndexOf('\0', StringComparison.Ordinal);
            return nul < 0 ? name : name.Substring(0, nul);
        }

        #endregion

        #region Private-Methods

        private static string Truncate(string s, int max)
        {
            if (s == null) return String.Empty;
            if (max < 0) max = 0;
            return s.Length <= max ? s : s.Substring(0, max);
        }

        #endregion
    }
}
