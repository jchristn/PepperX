namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// The lifecycle state of a frontend container. Values travel as camelCase strings.
    /// </summary>
    public enum WardenContainerStateEnum
    {
        /// <summary>
        /// Provisioning.
        /// </summary>
        Provisioning,

        /// <summary>
        /// Active.
        /// </summary>
        Active,

        /// <summary>
        /// Deleting.
        /// </summary>
        Deleting
    }
}
