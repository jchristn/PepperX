namespace PepperX.Core.Enums
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// What became of a request to release an open file or a lock.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum FileHoldReleaseOutcomeEnum
    {
        /// <summary>
        /// The client no longer holds it, in the shared state and in the memory of the server that served it.
        /// </summary>
        Released,

        /// <summary>
        /// The server that serves the client has not answered yet. The order stays, and the server carries it out when it can.
        /// </summary>
        Pending,

        /// <summary>
        /// The server that serves the client could not release it. The client still holds it.
        /// </summary>
        Failed
    }
}
