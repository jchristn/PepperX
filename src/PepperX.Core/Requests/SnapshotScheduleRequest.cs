namespace PepperX.Core.Requests
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// Create or replace a snapshot schedule. See <see cref="PepperX.Core.Models.SnapshotSchedule"/> for the fields.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class SnapshotScheduleRequest
    {
        #region Public-Members

        /// <summary>
        /// Name, unique within the container (letters, digits, <c>.</c>, <c>_</c>, <c>-</c>; at most 64 characters). The REST path supplies it, so it may be left out; when given it must match the path.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Five-field cron expression in UTC. Required.
        /// </summary>
        public string? Cron { get; set; } = null;

        /// <summary>
        /// Keep the newest this many snapshots (1 to 10000), or null.
        /// </summary>
        public int? KeepLast { get; set; } = null;

        /// <summary>
        /// Keep the newest snapshot of each of the last this many hours (1 to 10000), or null.
        /// </summary>
        public int? KeepHourly { get; set; } = null;

        /// <summary>
        /// Keep the newest snapshot of each of the last this many days (1 to 10000), or null.
        /// </summary>
        public int? KeepDaily { get; set; } = null;

        /// <summary>
        /// Keep the newest snapshot of each of the last this many weeks (1 to 10000), or null.
        /// </summary>
        public int? KeepWeekly { get; set; } = null;

        /// <summary>
        /// Whether the schedule runs. Default true.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Refuse (409) when the container already has a schedule of this name, instead of replacing it. Default false.
        /// </summary>
        public bool CreateOnly { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotScheduleRequest()
        {
        }

        #endregion
    }
}
