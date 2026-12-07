namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// RESP clients by library name (M25.6).
    /// </summary>
    public class AnalyticsClientGroup
    {
        #region Public-Members

        /// <summary>
        /// <c>CLIENT SETINFO lib-name</c>, or <c>unknown</c>.
        /// </summary>
        public string Client { get; set; } = "unknown";

        /// <summary>
        /// Connections.
        /// </summary>
        public long Connections { get; set; } = 0;

        /// <summary>
        /// Commands per second over the last minute.
        /// </summary>
        public double CommandsPerSecond { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsClientGroup()
        {
        }

        #endregion
    }
}
