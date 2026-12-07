namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Response of <c>DELETE /v1.0/admin/analytics?confirm=true</c> (M25.6).
    /// </summary>
    public class AnalyticsResetResult
    {
        #region Public-Members

        /// <summary>
        /// Rows deleted.
        /// </summary>
        public long DeletedRows { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsResetResult()
        {
        }

        #endregion
    }
}
