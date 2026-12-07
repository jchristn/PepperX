namespace PepperX.Core.Enums
{
    /// <summary>
    /// How an expiration argument was given (Redis <c>EX</c>, <c>PX</c>, <c>EXAT</c>, <c>PXAT</c>,
    /// <c>KEEPTTL</c>, <c>PERSIST</c>). Relative forms are converted to an absolute time by the engine with its
    /// clock, so Durable mode can use PostgreSQL's.
    /// </summary>
    public enum ExpirationKindEnum
    {
        /// <summary>
        /// No expiration argument: a write clears any expiry (as <c>SET</c> does); a read leaves it alone.
        /// </summary>
        None,

        /// <summary>
        /// Relative seconds (<c>EX</c>, <c>EXPIRE</c>, <c>SETEX</c>).
        /// </summary>
        Seconds,

        /// <summary>
        /// Relative milliseconds (<c>PX</c>, <c>PEXPIRE</c>, <c>PSETEX</c>).
        /// </summary>
        Milliseconds,

        /// <summary>
        /// Absolute Unix time in seconds (<c>EXAT</c>, <c>EXPIREAT</c>).
        /// </summary>
        UnixSeconds,

        /// <summary>
        /// Absolute Unix time in milliseconds (<c>PXAT</c>, <c>PEXPIREAT</c>).
        /// </summary>
        UnixMilliseconds,

        /// <summary>
        /// Keep the current expiry (<c>KEEPTTL</c>).
        /// </summary>
        KeepTtl,

        /// <summary>
        /// Remove the expiry (<c>PERSIST</c> option of <c>GETEX</c>, <c>HGETEX</c>, <c>INCREX</c>).
        /// </summary>
        Persist
    }
}
