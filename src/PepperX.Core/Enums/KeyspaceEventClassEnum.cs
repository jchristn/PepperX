namespace PepperX.Core.Enums
{
    using System;

    /// <summary>
    /// Keyspace notification classes, one bit per Redis <c>notify-keyspace-events</c> flag character.
    /// </summary>
    [Flags]
    public enum KeyspaceEventClassEnum
    {
        /// <summary>
        /// No notifications.
        /// </summary>
        None = 0,

        /// <summary>
        /// K: publish on <c>__keyspace@&lt;db&gt;__</c> channels.
        /// </summary>
        Keyspace = 1 << 0,

        /// <summary>
        /// E: publish on <c>__keyevent@&lt;db&gt;__</c> channels.
        /// </summary>
        Keyevent = 1 << 1,

        /// <summary>
        /// g: generic commands (DEL, EXPIRE, RENAME, and so on).
        /// </summary>
        Generic = 1 << 2,

        /// <summary>
        /// $: string commands.
        /// </summary>
        String = 1 << 3,

        /// <summary>
        /// l: list commands.
        /// </summary>
        List = 1 << 4,

        /// <summary>
        /// s: set commands.
        /// </summary>
        Set = 1 << 5,

        /// <summary>
        /// h: hash commands.
        /// </summary>
        Hash = 1 << 6,

        /// <summary>
        /// z: sorted set commands.
        /// </summary>
        SortedSet = 1 << 7,

        /// <summary>
        /// x: expired events.
        /// </summary>
        Expired = 1 << 8,

        /// <summary>
        /// e: evicted events.
        /// </summary>
        Evicted = 1 << 9,

        /// <summary>
        /// t: stream commands.
        /// </summary>
        Stream = 1 << 10,

        /// <summary>
        /// d: module key type events (JSON, probabilistic types, time series, vector sets).
        /// </summary>
        Module = 1 << 11,

        /// <summary>
        /// b: the class Redis 8 groups under <c>A</c> after d.
        /// </summary>
        ClassB = 1 << 12,

        /// <summary>
        /// a: the class Redis 8 groups under <c>A</c> after b.
        /// </summary>
        ClassA = 1 << 13,

        /// <summary>
        /// n: new key events. Not included in <c>A</c>.
        /// </summary>
        New = 1 << 14,

        /// <summary>
        /// o: overwritten key events. Not included in <c>A</c>.
        /// </summary>
        Overwritten = 1 << 15,

        /// <summary>
        /// c: type-changed events. Not included in <c>A</c>.
        /// </summary>
        TypeChanged = 1 << 16,

        /// <summary>
        /// m: key miss events. Not included in <c>A</c>.
        /// </summary>
        KeyMiss = 1 << 17,

        /// <summary>
        /// S: Redis 8 subkey class. Not included in <c>A</c>.
        /// </summary>
        ClassUpperS = 1 << 18,

        /// <summary>
        /// T: Redis 8 subkey class. Not included in <c>A</c>.
        /// </summary>
        ClassUpperT = 1 << 19,

        /// <summary>
        /// I: Redis 8 subkey class. Not included in <c>A</c>.
        /// </summary>
        ClassUpperI = 1 << 20,

        /// <summary>
        /// V: Redis 8 subkey class. Not included in <c>A</c>.
        /// </summary>
        ClassUpperV = 1 << 21,

        /// <summary>
        /// A: alias for g$lshzxetdba.
        /// </summary>
        All = Generic | String | List | Set | Hash | SortedSet | Expired | Evicted | Stream | Module | ClassB | ClassA
    }
}
