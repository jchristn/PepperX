namespace PepperX.Core.Enums
{
    using System;

    /// <summary>
    /// Properties of a data-type command, as in Redis's command table.
    /// </summary>
    [Flags]
    public enum DataTypeCommandFlagsEnum
    {
        /// <summary>
        /// No flags.
        /// </summary>
        None = 0,

        /// <summary>
        /// The command may modify data (Redis <c>write</c>).
        /// </summary>
        Write = 1,

        /// <summary>
        /// The command never modifies data (Redis <c>readonly</c>).
        /// </summary>
        ReadOnly = 2,

        /// <summary>
        /// Refused when memory is full in Memory mode (Redis <c>denyoom</c>).
        /// </summary>
        DenyOom = 4,

        /// <summary>
        /// The command may block (Redis <c>blocking</c>); its parsed form carries the timeout.
        /// </summary>
        Blocking = 8,

        /// <summary>
        /// The command reads or changes the whole container (<c>FLUSHDB</c>, <c>KEYS</c>, <c>SCAN</c>,
        /// <c>DBSIZE</c>, <c>RANDOMKEY</c>) and takes the Memory container gate's write side (D9).
        /// </summary>
        ContainerWide = 16,

        /// <summary>
        /// O(1) or O(log N) (Redis <c>fast</c>).
        /// </summary>
        Fast = 32,

        /// <summary>
        /// Answered without the engine (<c>HELP</c> subcommands).
        /// </summary>
        NoEngine = 64,

        /// <summary>
        /// Key positions depend on the arguments (Redis <c>movablekeys</c>).
        /// </summary>
        MovableKeys = 128
    }
}
