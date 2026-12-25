namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// Map a Kerberos principal to a user.
    /// </summary>
    public class WardenKerberosPrincipalMapRequest
    {
        #region Public-Members

        /// <summary>
        /// Principal without the realm, for example <c>alice</c>.
        /// </summary>
        public string? Principal { get; set; } = null;

        /// <summary>
        /// User ID.
        /// </summary>
        public string? UserId { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenKerberosPrincipalMapRequest()
        {
        }

        #endregion
    }
}
