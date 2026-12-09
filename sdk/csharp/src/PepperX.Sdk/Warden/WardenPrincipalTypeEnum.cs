namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// The kind of principal behind a session or audit record. Values travel as camelCase strings.
    /// </summary>
    public enum WardenPrincipalTypeEnum
    {
        /// <summary>
        /// Administrator.
        /// </summary>
        Administrator,

        /// <summary>
        /// User.
        /// </summary>
        User,

        /// <summary>
        /// Credential.
        /// </summary>
        Credential
    }
}
