namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// The kind of authenticated principal.
    /// </summary>
    public enum PrincipalTypeEnum
    {
        /// <summary>
        /// A system administrator.
        /// </summary>
        Administrator,

        /// <summary>
        /// A tenant user.
        /// </summary>
        User,

        /// <summary>
        /// A tenant credential (API key).
        /// </summary>
        Credential
    }
}
