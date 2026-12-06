namespace PepperX.Core.Enums
{
    /// <summary>
    /// Where <c>XREAD</c>, <c>XREADGROUP</c>, and the group commands start reading.
    /// </summary>
    public enum StreamReadStartKindEnum
    {
        /// <summary>
        /// After (or, for groups, from) an explicit id.
        /// </summary>
        Id,

        /// <summary>
        /// <c>$</c>: only entries added after the call (the stream's last id at call time).
        /// </summary>
        NewEntries,

        /// <summary>
        /// <c>+</c>: the stream's last entry (<c>XREAD</c> only).
        /// </summary>
        LastEntry,

        /// <summary>
        /// <c>&gt;</c>: entries never delivered to the group (<c>XREADGROUP</c> only).
        /// </summary>
        Undelivered
    }
}
