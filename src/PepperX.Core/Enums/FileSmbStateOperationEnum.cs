namespace PepperX.Core.Enums
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// What a server outside the cluster asks of the SMB state (<c>POST /v1.0/fs/state/instances/{id}/smb</c>, internal).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum FileSmbStateOperationEnum
    {
        /// <summary>
        /// Read the state of a file.
        /// </summary>
        Read,

        /// <summary>
        /// Replace what the instance holds on a file.
        /// </summary>
        Replace,

        /// <summary>
        /// Wait until the state changes, then read it.
        /// </summary>
        Wait,

        /// <summary>
        /// Ask the holder of an oplock or lease to give it up.
        /// </summary>
        Break
    }
}
