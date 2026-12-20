namespace PepperX.Core.Enums
{
    using System.Runtime.Serialization;

    /// <summary>
    /// Whether a controller or a storage node uses the settings of the cluster.
    /// </summary>
    public enum ControllerSettingsStateEnum
    {
        /// <summary>
        /// It uses them.
        /// </summary>
        [EnumMember(Value = "Applied")]
        Applied,

        /// <summary>
        /// It does not use the latest revision yet.
        /// </summary>
        [EnumMember(Value = "Pending")]
        Pending,

        /// <summary>
        /// It could not apply them and keeps its own values.
        /// </summary>
        [EnumMember(Value = "Failed")]
        Failed,

        /// <summary>
        /// It does not answer. It gets them when it returns.
        /// </summary>
        [EnumMember(Value = "Offline")]
        Offline
    }
}
