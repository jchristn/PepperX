namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// A snapshot schedule to create or replace. The name comes from the path.
    /// </summary>
    public class SnapshotScheduleRequest
    {
        #region Public-Members

        /// <summary>Five UTC cron fields, or <c>@hourly</c>, <c>@daily</c>, <c>@weekly</c>, <c>@monthly</c> (required).</summary>
        public string? Cron { get; set; } = null;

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

        /// <summary>Refuse (409) when a schedule of this name exists, instead of replacing it.</summary>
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
