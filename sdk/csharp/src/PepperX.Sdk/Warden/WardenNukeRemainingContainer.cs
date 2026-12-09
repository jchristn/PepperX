namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// A backend container a tenant nuke could not delete yet.
    /// </summary>
    public class WardenNukeRemainingContainer
    {
        #region Public-Members

        /// <summary>
        /// Container ID.
        /// </summary>
        public string? ContainerId { get; set; } = null;

        /// <summary>
        /// Name.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Backend container name in PepperX.
        /// </summary>
        public string? BackendName { get; set; } = null;

        /// <summary>
        /// Lifecycle state.
        /// </summary>
        public string? State { get; set; } = null;

        /// <summary>
        /// Why it remains.
        /// </summary>
        public string? Reason { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenNukeRemainingContainer()
        {
        }

        #endregion
    }
}
