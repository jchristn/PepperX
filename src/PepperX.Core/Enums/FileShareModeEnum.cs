namespace PepperX.Core.Enums
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// Access asked for, or denied to others, by an open taken through the filesystem state routes.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum FileShareModeEnum
    {
        /// <summary>
        /// Nothing.
        /// </summary>
        None,

        /// <summary>
        /// Reading.
        /// </summary>
        Read,

        /// <summary>
        /// Writing.
        /// </summary>
        Write,

        /// <summary>
        /// Reading and writing.
        /// </summary>
        Both
    }
}
