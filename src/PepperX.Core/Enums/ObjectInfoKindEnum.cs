namespace PepperX.Core.Enums
{
    /// <summary>
    /// The <c>OBJECT</c> subcommand being answered.
    /// </summary>
    public enum ObjectInfoKindEnum
    {
        /// <summary>
        /// <c>OBJECT ENCODING</c>.
        /// </summary>
        Encoding,

        /// <summary>
        /// <c>OBJECT FREQ</c> (LFU policies only).
        /// </summary>
        Frequency,

        /// <summary>
        /// <c>OBJECT IDLETIME</c> (non-LFU policies only).
        /// </summary>
        IdleTime,

        /// <summary>
        /// <c>OBJECT REFCOUNT</c>.
        /// </summary>
        RefCount
    }
}
