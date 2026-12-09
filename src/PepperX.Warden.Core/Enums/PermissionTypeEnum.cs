namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// Whether a permission allows or denies.
    /// </summary>
    public enum PermissionTypeEnum
    {
        /// <summary>
        /// Allows the operation.
        /// </summary>
        Permit,

        /// <summary>
        /// Denies the operation; wins over any permit.
        /// </summary>
        Deny
    }
}
