namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// An SMB sign-in method. Values travel as camelCase strings.
    /// </summary>
    public enum WardenSmbAuthMethodEnum
    {
        /// <summary>
        /// A credential's access key as the user name and its secret key as the password.
        /// </summary>
        AccessKey,

        /// <summary>
        /// A user's ID as the user name and the user's SMB password.
        /// </summary>
        Password,

        /// <summary>
        /// Kerberos. Not available in this version of Warden.
        /// </summary>
        Kerberos
    }
}
