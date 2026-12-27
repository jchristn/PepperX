namespace PepperX.Core.Enums
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What a seek looks for (NFSv4.2 <c>SEEK</c>, <c>lseek</c> with <c>SEEK_DATA</c> and <c>SEEK_HOLE</c>; archive/FILE_PROTOCOLS_PLAN.md
    /// FP2.4).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum FileSeekTargetEnum
    {
        /// <summary>
        /// The first byte at or after the offset that holds data.
        /// </summary>
        [EnumMember(Value = "Data")]
        Data,

        /// <summary>
        /// The first byte at or after the offset that is in a hole; the end of the object counts as a hole.
        /// </summary>
        [EnumMember(Value = "Hole")]
        Hole
    }
}
