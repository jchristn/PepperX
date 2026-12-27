namespace PepperX.Core.Enums
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// Outcome of an operation on the SMB state.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum FileSmbStateOutcomeEnum
    {
        /// <summary>
        /// Done.
        /// </summary>
        Done,

        /// <summary>
        /// The state changed, or an NFS lock is in the way: read it and decide again.
        /// </summary>
        Changed,

        /// <summary>
        /// An NFS open does not allow an added open.
        /// </summary>
        ShareConflict,

        /// <summary>
        /// A later change of the same file was applied already; nothing changed.
        /// </summary>
        Stale
    }
}
