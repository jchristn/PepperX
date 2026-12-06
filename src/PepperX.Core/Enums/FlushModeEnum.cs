namespace PepperX.Core.Enums
{
    /// <summary>
    /// <c>FLUSHDB</c> and <c>FLUSHALL</c> mode. Both modes complete the flush before replying; <c>ASYNC</c> is accepted for
    /// compatibility.
    /// </summary>
    public enum FlushModeEnum
    {
        /// <summary>
        /// No option given.
        /// </summary>
        Default,

        /// <summary>
        /// <c>SYNC</c>.
        /// </summary>
        Sync,

        /// <summary>
        /// <c>ASYNC</c>.
        /// </summary>
        Async
    }
}
