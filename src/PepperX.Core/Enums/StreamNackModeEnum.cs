namespace PepperX.Core.Enums
{
    /// <summary>
    /// How <c>XNACK</c> releases messages (Redis 8.8).
    /// </summary>
    public enum StreamNackModeEnum
    {
        /// <summary>
        /// <c>SILENT</c>: release without changing the delivery count.
        /// </summary>
        Silent,

        /// <summary>
        /// <c>FAIL</c>: release and count a failed delivery.
        /// </summary>
        Fail,

        /// <summary>
        /// <c>FATAL</c>: release and mark the delivery count as exhausted.
        /// </summary>
        Fatal
    }
}
