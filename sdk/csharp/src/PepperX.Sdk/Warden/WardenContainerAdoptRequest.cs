namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// Adopt an existing backend container into a tenant.
    /// </summary>
    public class WardenContainerAdoptRequest
    {
        #region Public-Members

        /// <summary>
        /// Backend container name in PepperX.
        /// </summary>
        public string? BackendName { get; set; } = null;

        /// <summary>
        /// Name.
        /// </summary>
        public string? Name { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenContainerAdoptRequest()
        {
        }

        #endregion
    }
}
