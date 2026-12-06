namespace PepperX.Server.Api.S3
{
    using System;
    using PepperX.Core.Analytics;

    /// <summary>
    /// What an S3 handler wrapper leaves in <c>S3Context.Metadata</c> when the handler failed with an S3 error, so
    /// the post-request analytics record carries the operation and the error code (M25-03). Successful requests
    /// leave the series handle itself.
    /// </summary>
    internal sealed class S3AnalyticsMark
    {
        #region Internal-Members

        /// <summary>
        /// Series of the operation.
        /// </summary>
        internal readonly AnalyticsSeriesHandle Series;

        /// <summary>
        /// S3 error code, or null.
        /// </summary>
        internal readonly string? ErrorCode;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="series">Series.</param>
        /// <param name="errorCode">Error code.</param>
        internal S3AnalyticsMark(AnalyticsSeriesHandle series, string? errorCode)
        {
            Series = series ?? throw new ArgumentNullException(nameof(series));
            ErrorCode = errorCode;
        }

        #endregion
    }
}
