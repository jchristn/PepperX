namespace PepperX.Core.Enums
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// What a rollback would do to a key.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum SnapshotRollbackChangeEnum
    {
        /// <summary>
        /// Write the snapshot's value over a live one that differs, or bring back a missing key.
        /// </summary>
        Restore,

        /// <summary>
        /// Delete a live key that the snapshot does not hold.
        /// </summary>
        Delete
    }
}
