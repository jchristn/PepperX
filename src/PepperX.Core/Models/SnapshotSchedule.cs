namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Helpers;

    /// <summary>
    /// A snapshot schedule: takes snapshots of one container on a cron schedule and keeps those its rules say. A scheduled
    /// snapshot is kept when any rule keeps it: one of the newest <see cref="KeepLast"/>, or the newest of one of the last
    /// <see cref="KeepHourly"/> hours, <see cref="KeepDaily"/> days, or <see cref="KeepWeekly"/> weeks (UTC). A schedule with no
    /// rule keeps every snapshot it takes.
    /// </summary>
    public class SnapshotSchedule
    {
        #region Public-Members

        /// <summary>
        /// Schedule identifier (prefix <c>sch_</c>).
        /// </summary>
        public string Id
        {
            get
            {
                return _Id;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Id));
                _Id = value;
            }
        }

        /// <summary>
        /// Identifier of the container.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// Name of the container.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// Name, unique within the container (at most 64 characters). Snapshots it takes are named <c>{Name}-yyyyMMdd-HHmmss</c> (UTC).
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Five-field cron expression in UTC: minute, hour, day of month, month, day of week (0 or 7 is Sunday). Each field takes
        /// <c>*</c>, a number, a range <c>a-b</c>, a list <c>a,b</c>, and a step <c>*/n</c> or <c>a-b/n</c>. The shorthands
        /// <c>@hourly</c>, <c>@daily</c>, <c>@weekly</c>, and <c>@monthly</c> are accepted too.
        /// </summary>
        public string Cron { get; set; } = String.Empty;

        /// <summary>
        /// Keep the newest this many snapshots of the schedule, or null.
        /// </summary>
        public int? KeepLast { get; set; } = null;

        /// <summary>
        /// Keep the newest snapshot of each of the last this many hours, or null.
        /// </summary>
        public int? KeepHourly { get; set; } = null;

        /// <summary>
        /// Keep the newest snapshot of each of the last this many days, or null.
        /// </summary>
        public int? KeepDaily { get; set; } = null;

        /// <summary>
        /// Keep the newest snapshot of each of the last this many weeks (weeks start on Monday), or null.
        /// </summary>
        public int? KeepWeekly { get; set; } = null;

        /// <summary>
        /// Whether the schedule runs.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// UTC time of the next run.
        /// </summary>
        public DateTime? NextRunUtc { get; set; } = null;

        /// <summary>
        /// UTC time of the last run.
        /// </summary>
        public DateTime? LastRunUtc { get; set; } = null;

        /// <summary>
        /// Snapshot the last run took.
        /// </summary>
        public string? LastSnapshotId { get; set; } = null;

        /// <summary>
        /// Why the last run failed, or null when it succeeded.
        /// </summary>
        public string? LastError { get; set; } = null;

        /// <summary>
        /// UTC creation time.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// UTC time of the last change.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        #endregion

        #region Private-Members

        private string _Id = IdGenerator.GenerateSnapshotScheduleId();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with a new identifier.
        /// </summary>
        public SnapshotSchedule()
        {
        }

        #endregion
    }
}
