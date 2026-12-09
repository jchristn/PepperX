namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// One readiness check.
    /// </summary>
    public class WardenReadinessCheck
    {
        #region Public-Members

        /// <summary>
        /// Check name.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Whether the check passed.
        /// </summary>
        public bool Ready { get; set; } = false;

        /// <summary>
        /// Detail.
        /// </summary>
        public string? Detail { get; set; } = null;

        /// <summary>
        /// Whether the dependency is degraded.
        /// </summary>
        public bool Degraded { get; set; } = false;

        /// <summary>
        /// Check duration in milliseconds.
        /// </summary>
        public double DurationMs { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenReadinessCheck()
        {
        }

        #endregion
    }
}
