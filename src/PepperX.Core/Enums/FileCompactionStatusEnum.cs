namespace PepperX.Core.Enums
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// How a compaction of one object ended (archive/FILE_PROTOCOLS_PLAN.md FP2.5).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum FileCompactionStatusEnum
    {
        /// <summary>
        /// Small pieces were rewritten into new data extents.
        /// </summary>
        [EnumMember(Value = "Compacted")]
        Compacted,

        /// <summary>
        /// Nothing needed rewriting.
        /// </summary>
        [EnumMember(Value = "NotNeeded")]
        NotNeeded,

        /// <summary>
        /// The object changed while the compaction read it; nothing was committed, and it is tried again later.
        /// </summary>
        [EnumMember(Value = "Conflict")]
        Conflict,

        /// <summary>
        /// The object is gone or no longer holds bytes.
        /// </summary>
        [EnumMember(Value = "Gone")]
        Gone,

        /// <summary>
        /// Compaction is off (<c>Files.CompactionMaxBytesPerSecond</c> is 0).
        /// </summary>
        [EnumMember(Value = "Disabled")]
        Disabled
    }
}
