namespace PepperX.Core.Enums
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// Kind of a byte-range lock taken through the filesystem state routes.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum FileLockTypeEnum
    {
        /// <summary>
        /// A shared lock: other read locks may overlap it.
        /// </summary>
        Read,

        /// <summary>
        /// An exclusive lock: no other lock may overlap it.
        /// </summary>
        Write
    }
}
