namespace PepperX.Warden.Core.Responses
{
    using System;

    /// <summary>
    /// The liveness response.
    /// </summary>
    public class HealthReport
    {
        /// <summary>
        /// "Healthy" when the process is serving requests.
        /// </summary>
        public string Status { get; set; } = "Healthy";

        /// <summary>
        /// Product name.
        /// </summary>
        public string Product { get; set; } = Constants.ProductName;

        /// <summary>
        /// Product version.
        /// </summary>
        public string Version { get; set; } = Constants.ProductVersion;

        /// <summary>
        /// When the process started, UTC.
        /// </summary>
        public DateTime StartTimeUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Milliseconds since start. Minimum 0.
        /// </summary>
        public double UptimeMs { get; set; } = 0;
    }
}
