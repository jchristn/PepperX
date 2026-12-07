namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// The result of <c>DELETE /v1.0/admin/analytics?confirm=true</c>.
    /// </summary>
    public class AnalyticsResetResult
    {
        #region Public-Members

        /// <summary>Rows or buckets deleted.</summary>
        public long DeletedRows { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsResetResult()
        {
        }

        #endregion
    }
}
