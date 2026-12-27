namespace PepperX.Core.Enums
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// Protocol of an instance that keeps its file protocol state on the controllers.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum FileStateProtocolEnum
    {
        /// <summary>
        /// NFS and NLM.
        /// </summary>
        Nfs,

        /// <summary>
        /// SMB.
        /// </summary>
        Smb
    }
}
