namespace PepperX.Core.Enums
{
    /// <summary>
    /// Distribution requested from the analytics histogram view (<c>measure</c> query parameter).
    /// </summary>
    public enum AnalyticsMeasureEnum
    {
        /// <summary>
        /// Time to first byte, in milliseconds.
        /// </summary>
        Ttfb = 0,

        /// <summary>
        /// Total time, in milliseconds.
        /// </summary>
        Total = 1,

        /// <summary>
        /// Request size, in bytes.
        /// </summary>
        RequestBytes = 2,

        /// <summary>
        /// Response size, in bytes.
        /// </summary>
        ResponseBytes = 3
    }
}
