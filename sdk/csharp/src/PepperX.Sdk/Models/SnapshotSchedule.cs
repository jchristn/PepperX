namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// A schedule that takes snapshots of a container and prunes the ones it took by its keep rules.
    /// </summary>
    public class SnapshotSchedule
    {
        #region Public-Members

        /// <summary>Schedule identifier (<c>sch_</c>...).</summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>Identifier of the container.</summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>Container name.</summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>Schedule name, unique within the container.</summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>Five UTC cron fields, or <c>@hourly</c>, <c>@daily</c>, <c>@weekly</c>, <c>@monthly</c>.</summary>
        public string Cron { get; set; } = String.Empty;

        /// <summary>Keep the newest N, or null.</summary>
        public int? KeepLast { get; set; } = null;

        /// <summary>Keep the newest of each of the last N hours, or null.</summary>
        public int? KeepHourly { get; set; } = null;

        /// <summary>Keep the newest of each of the last N days, or null.</summary>
        public int? KeepDaily { get; set; } = null;

        /// <summary>Keep the newest of each of the last N ISO weeks, or null.</summary>
        public int? KeepWeekly { get; set; } = null;

        /// <summary>Whether the schedule runs.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>When it runs next, or null.</summary>
        public DateTime? NextRunUtc { get; set; } = null;

        /// <summary>When it last ran, or null.</summary>
        public DateTime? LastRunUtc { get; set; } = null;

        /// <summary>Snapshot it last took, or null.</summary>
        public string? LastSnapshotId { get; set; } = null;

        /// <summary>Why the last run failed, or null.</summary>
        public string? LastError { get; set; } = null;

        /// <summary>When the schedule was created.</summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>When the schedule last changed.</summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotSchedule()
        {
        }

        #endregion
    }
}
