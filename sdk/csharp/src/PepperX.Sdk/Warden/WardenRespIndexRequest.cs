namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// Map a container to a RESP database index.
    /// </summary>
    public class WardenRespIndexRequest
    {
        #region Public-Members

        /// <summary>
        /// RESP database index.
        /// </summary>
        public int? Index { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenRespIndexRequest()
        {
        }

        #endregion
    }
}
