namespace PepperX.Core.Resp
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The connection and server commands PepperX's RESP layer answers itself (<c>PING</c>, <c>HELLO</c>,
    /// <c>SELECT</c>, <c>CLIENT</c>, <c>CONFIG</c>, <c>INFO</c>, <c>MULTI</c>, pub/sub, and the rest), each with its
    /// implemented subcommands. Their arity, flags, ACL categories, and key specs come from the pinned Redis's
    /// <c>COMMAND INFO</c> through <see cref="RespCommandTable"/>; their handlers stay in PepperX.Server. Every other
    /// command PepperX accepts is a data-type command (<see cref="PepperX.Core.DataTypes.Parsing.DataTypeCommandParser.Specs"/>).
    /// Thread safety: immutable after type initialization.
    /// </summary>
    public static class RespServerCommandNames
    {
        #region Public-Members

        /// <summary>
        /// The commands by lower-case name, in table order, each with its implemented subcommands (short lower-case
        /// names; empty for a plain command). Never null.
        /// </summary>
        public static IReadOnlyDictionary<string, IReadOnlyList<string>> All => _Names;

        /// <summary>
        /// Metadata for server commands Redis does not have (<c>PEPPERX.SELECT</c>), by lowercase name, which the
        /// command table turns into <c>COMMAND INFO</c> and <c>COMMAND DOCS</c> entries.
        /// </summary>
        public static IReadOnlyDictionary<string, RespExtensionCommand> Extensions => _Extensions;

        #endregion

        #region Private-Members

        private static readonly Dictionary<string, RespExtensionCommand> _Extensions = new Dictionary<string, RespExtensionCommand>(StringComparer.Ordinal)
        {
            {
                "pepperx.select",
                new RespExtensionCommand(
                    "pepperx.select",
                    2,
                    new string[] { "loading", "stale", "fast" },
                    new string[] { "@fast", "@connection" },
                    "Changes the selected container to a named PepperX container.",
                    "connection",
                    "O(1)",
                    new string[] { "container" })
            },
            {
                "pepperx.snapshot.select",
                new RespExtensionCommand(
                    "pepperx.snapshot.select",
                    -2,
                    new string[] { "loading", "stale", "noscript" },
                    new string[] { "@connection", "@read" },
                    "Reads a snapshot of a container, read-only, until NONE, SELECT, PEPPERX.SELECT, or RESET.",
                    "connection",
                    "O(1)",
                    new string[] { "container", "snapshot" })
            },
            {
                "pepperx.scriptcontext",
                new RespExtensionCommand(
                    "pepperx.scriptcontext",
                    2,
                    new string[] { "admin", "noscript", "loading", "stale" },
                    new string[] { "@admin", "@dangerous", "@scripting" },
                    "Sets what the scripts of this connection may do.",
                    "scripting",
                    "O(N) where N is the size of the context",
                    new string[] { "context" })
            },
            {
                "pepperx.scriptdenials",
                new RespExtensionCommand(
                    "pepperx.scriptdenials",
                    1,
                    new string[] { "admin", "noscript", "loading", "stale" },
                    new string[] { "@admin", "@dangerous", "@scripting" },
                    "Returns the commands refused to the scripts of this connection since the last call.",
                    "scripting",
                    "O(N) where N is the number of refused commands",
                    Array.Empty<string>())
            }
        };

        private static readonly Dictionary<string, IReadOnlyList<string>> _Names = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            { "ping", Array.Empty<string>() },
            { "echo", Array.Empty<string>() },
            { "hello", Array.Empty<string>() },
            { "auth", Array.Empty<string>() },
            { "select", Array.Empty<string>() },
            { "quit", Array.Empty<string>() },
            { "reset", Array.Empty<string>() },
            { "time", Array.Empty<string>() },
            { "lastsave", Array.Empty<string>() },
            { "info", Array.Empty<string>() },
            { "client", new string[] { "id", "getname", "setname", "info", "list", "no-evict", "no-touch", "setinfo", "unblock", "help" } },
            { "command", new string[] { "count", "docs", "info", "list", "getkeys", "getkeysandflags", "help" } },
            { "config", new string[] { "get", "set", "resetstat", "help" } },
            { "multi", Array.Empty<string>() },
            { "exec", Array.Empty<string>() },
            { "discard", Array.Empty<string>() },
            { "watch", Array.Empty<string>() },
            { "unwatch", Array.Empty<string>() },
            { "subscribe", Array.Empty<string>() },
            { "psubscribe", Array.Empty<string>() },
            { "ssubscribe", Array.Empty<string>() },
            { "unsubscribe", Array.Empty<string>() },
            { "punsubscribe", Array.Empty<string>() },
            { "sunsubscribe", Array.Empty<string>() },
            { "publish", Array.Empty<string>() },
            { "spublish", Array.Empty<string>() },
            { "pubsub", new string[] { "channels", "numsub", "numpat", "shardchannels", "shardnumsub", "help" } },
            { "function", new string[] { "load", "delete", "list", "stats", "kill", "flush", "dump", "restore", "help" } },
            { "script", new string[] { "load", "exists", "flush", "kill", "debug", "help" } },
            { "pepperx.select", Array.Empty<string>() },
            { "pepperx.snapshot.select", Array.Empty<string>() },
            { "pepperx.scriptcontext", Array.Empty<string>() },
            { "pepperx.scriptdenials", Array.Empty<string>() }
        };

        #endregion
    }
}
