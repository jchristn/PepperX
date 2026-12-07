namespace PepperX.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Responses;

    /// <summary>
    /// Open multipart uploads for the analytics live view: the first uploads, oldest first, and the total count.
    /// </summary>
    public sealed class AnalyticsUploadList
    {
        #region Public-Members

        /// <summary>
        /// Uploads listed.
        /// </summary>
        public List<AnalyticsUploadInfo> Uploads { get; set; } = new List<AnalyticsUploadInfo>();

        /// <summary>
        /// Open uploads in all.
        /// </summary>
        public long TotalCount { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsUploadList()
        {
        }

        #endregion
    }
}
