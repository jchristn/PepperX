namespace PepperX.Core.Enums
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// How durable a file write must be before it is answered (archive/FILE_PROTOCOLS_PLAN.md, "File data path"): the NFS
    /// <c>stable_how</c> values, which SMB write-through maps onto.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum FileWriteStabilityEnum
    {
        /// <summary>
        /// Buffered in this controller's write-back buffer and committed later (NFS <c>UNSTABLE</c>, SMB without write-through).
        /// </summary>
        [EnumMember(Value = "Unstable")]
        Unstable,

        /// <summary>
        /// Committed before the answer (NFS <c>DATA_SYNC</c>); PepperX commits data and attributes together, as for FileSync.
        /// </summary>
        [EnumMember(Value = "DataSync")]
        DataSync,

        /// <summary>
        /// Committed before the answer (NFS <c>FILE_SYNC</c>, SMB write-through).
        /// </summary>
        [EnumMember(Value = "FileSync")]
        FileSync
    }
}
