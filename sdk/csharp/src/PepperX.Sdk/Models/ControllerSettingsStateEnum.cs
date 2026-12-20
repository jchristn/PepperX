namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Whether a controller or a storage node uses the settings of the cluster.
    /// </summary>
    public enum ControllerSettingsStateEnum
    {
        /// <summary>
        /// It uses them.
        /// </summary>
        Applied,

        /// <summary>
        /// It does not use the latest revision yet.
        /// </summary>
        Pending,

        /// <summary>
        /// It could not apply them and keeps its own values. It tries again.
        /// </summary>
        Failed,

        /// <summary>
        /// It does not answer. It gets them when it returns.
        /// </summary>
        Offline,

        /// <summary>
        /// A state this version of the SDK does not recognize.
        /// </summary>
        Unknown
    }
}
