namespace PepperX.Core.Scripting.Host
{
    using System;

    /// <summary>
    /// Flags that a script declares in its first line (<c>#!lua flags=no-writes,allow-oom</c>).
    /// </summary>
    [Flags]
    internal enum ScriptFlagsEnum
    {
        /// <summary>No flags.</summary>
        None = 0,

        /// <summary><c>no-writes</c>: the script may not write.</summary>
        NoWrites = 1,

        /// <summary><c>allow-oom</c>: the script may run, and write, over the memory limit.</summary>
        AllowOom = 2,

        /// <summary><c>allow-stale</c>: accepted and ignored.</summary>
        AllowStale = 4,

        /// <summary><c>no-cluster</c>: accepted and ignored.</summary>
        NoCluster = 8,

        /// <summary><c>allow-cross-slot-keys</c>: accepted and ignored.</summary>
        AllowCrossSlotKeys = 16
    }
}
