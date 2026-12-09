namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// Warden's health answer.
    /// </summary>
    public class WardenHealth
    {
        #region Public-Members

        /// <summary>
        /// Health status, for example <c>Healthy</c>.
        /// </summary>
        public string? Status { get; set; } = null;

        /// <summary>
        /// Product name.
        /// </summary>
        public string? Product { get; set; } = null;

        /// <summary>
        /// Product version.
        /// </summary>
        public string? Version { get; set; } = null;

        /// <summary>
        /// Process start time, UTC.
        /// </summary>
        public DateTime? StartTimeUtc { get; set; } = null;

        /// <summary>
        /// Uptime in milliseconds.
        /// </summary>
        public double UptimeMs { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenHealth()
        {
        }

        #endregion
    }
}
