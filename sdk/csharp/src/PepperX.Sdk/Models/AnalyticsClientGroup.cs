namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// RESP connections that share a client library name.
    /// </summary>
    public class AnalyticsClientGroup
    {
        #region Public-Members

        /// <summary>The <c>CLIENT SETINFO lib-name</c>, or <c>unknown</c>.</summary>
        public string Client { get; set; } = String.Empty;

        /// <summary>Open connections.</summary>
        public long Connections { get; set; } = 0;

        /// <summary>Commands per second.</summary>
        public double CommandsPerSecond { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsClientGroup()
        {
        }

        #endregion
    }
}
