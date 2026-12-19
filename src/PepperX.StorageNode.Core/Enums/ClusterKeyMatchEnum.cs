namespace PepperX.StorageNode.Core.Enums
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// Which cluster key a request was signed with.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ClusterKeyMatchEnum
    {
        /// <summary>
        /// The current key.
        /// </summary>
        Current,

        /// <summary>
        /// The previous key, during a rotation.
        /// </summary>
        Previous
    }
}
