namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// Create or update an account. Properties left null are not sent, so an update keeps their values.
    /// </summary>
    public class WardenAccountRequest
    {
        #region Public-Members

        /// <summary>
        /// Name.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Whether the record is active.
        /// </summary>
        public bool? Active { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenAccountRequest()
        {
        }

        #endregion
    }
}
