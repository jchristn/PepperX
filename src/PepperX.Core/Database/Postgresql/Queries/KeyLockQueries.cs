namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL for per-key advisory locks (D8). Lock ids come from <see cref="PepperX.Core.DataTypes.KeyLockOrder"/>.
    /// </summary>
    internal static class KeyLockQueries
    {
        /// <summary>
        /// The lock a script takes before any key lock on its last attempt, shared by every database and node: "PepperXS"
        /// in ASCII, in the number space of the key locks.
        /// </summary>
        internal const long ScriptLockId = 0x5065707065725853;

        /// <summary>
        /// Take one transaction-scoped lock. Parameter: <c>@id</c> bigint.
        /// </summary>
        internal const string Acquire = "SELECT pg_advisory_xact_lock(@id);";

        /// <summary>
        /// Take several transaction-scoped locks in array order. The caller passes the ids already in
        /// ascending order; <c>unnest</c> yields array elements in order. Parameter: <c>@ids</c> bigint[].
        /// </summary>
        internal const string AcquireMany = "SELECT pg_advisory_xact_lock(u.id) FROM unnest(@ids::bigint[]) AS u(id);";

        /// <summary>
        /// Wait at most this long for the locks that follow. Waiting longer ends the transaction with <c>55P03</c>.
        /// </summary>
        internal const string LimitWait = "SET LOCAL lock_timeout = 50;";

        /// <summary>
        /// Undo <see cref="LimitWait"/>.
        /// </summary>
        internal const string UnlimitWait = "SET LOCAL lock_timeout TO DEFAULT;";

        /// <summary>
        /// Try one transaction-scoped lock without waiting. Parameter: <c>@id</c> bigint. Returns boolean.
        /// </summary>
        internal const string TryAcquire = "SELECT pg_try_advisory_xact_lock(@id);";
    }
}
