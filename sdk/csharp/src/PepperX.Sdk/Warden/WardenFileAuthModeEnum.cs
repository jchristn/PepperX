namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// Whether a tenant accepts an NFS authentication method. Values travel as camelCase strings.
    /// </summary>
    public enum WardenFileAuthModeEnum
    {
        /// <summary>
        /// Not accepted.
        /// </summary>
        Off,

        /// <summary>
        /// Accepted alongside the other method.
        /// </summary>
        Allowed,

        /// <summary>
        /// Every mount must use it.
        /// </summary>
        Required
    }
}
