namespace PepperX.Core.Requests
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Take a snapshot of a container.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class SnapshotCreateRequest
    {
        #region Public-Members

        /// <summary>
        /// Name, unique within the container (1 to 128 characters: letters, digits, <c>.</c>, <c>_</c>, <c>-</c>, starting with a
        /// letter or digit; case-sensitive). Defaults to <c>snap-yyyyMMdd-HHmmss-fff</c> (UTC). A Failed snapshot of the same name,
        /// left by an earlier attempt, is deleted and gives the name up.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Optional description, at most 1024 characters.
        /// </summary>
        public string? Description { get; set; } = null;

        /// <summary>
        /// Days to keep the snapshot (1 to 36500), or null or 0 to keep it until it is deleted. Give this or <see cref="ExpiresUtc"/>,
        /// not both.
        /// </summary>
        public int? RetentionDays { get; set; } = null;

        /// <summary>
        /// UTC time to delete the snapshot at, or null.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotCreateRequest()
        {
        }

        #endregion
    }
}
