namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// The ways an SMB client authenticates to Warden (FILE_PROTOCOLS_PLAN.md F8). Guests and anonymous sessions are never
    /// accepted.
    /// </summary>
    public enum SmbAuthMethodEnum
    {
        /// <summary>
        /// NTLMv2 with a credential's access key as the user name and its secret as the password.
        /// </summary>
        AccessKey,

        /// <summary>
        /// NTLMv2 with a user's ID as the user name and the SMB password set for that user.
        /// </summary>
        Password,

        /// <summary>
        /// A Kerberos ticket for a principal mapped to a user in the tenant's realm. Not served yet: it needs OpenCIFS 0.4.0.
        /// </summary>
        Kerberos
    }
}
