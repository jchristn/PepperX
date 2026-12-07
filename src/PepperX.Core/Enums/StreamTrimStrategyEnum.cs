namespace PepperX.Core.Enums
{
    /// <summary>
    /// How a stream is trimmed (<c>XADD</c>, <c>XTRIM</c>).
    /// </summary>
    public enum StreamTrimStrategyEnum
    {
        /// <summary>
        /// No trimming.
        /// </summary>
        None,

        /// <summary>
        /// <c>MAXLEN</c>: keep at most a number of entries.
        /// </summary>
        MaxLength,

        /// <summary>
        /// <c>MINID</c>: remove entries with ids below a threshold.
        /// </summary>
        MinId
    }
}
