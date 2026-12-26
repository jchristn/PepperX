namespace PepperX.Core.Enums
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// Outcome of an operation on the NFS state.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum FileNfsStateOutcomeEnum
    {
        /// <summary>
        /// Done, granted, or allowed.
        /// </summary>
        Done,

        /// <summary>
        /// Another holder is in the way.
        /// </summary>
        Conflict,

        /// <summary>
        /// The owner holds the most ranges it may hold.
        /// </summary>
        LimitReached,

        /// <summary>
        /// The grace period is not the one the caller named; nothing changed.
        /// </summary>
        Grace,

        /// <summary>
        /// A later change of the same item was applied already; nothing changed.
        /// </summary>
        Stale
    }
}
