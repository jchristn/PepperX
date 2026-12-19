namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// Moves that bring every volume near the mean fill.
    /// </summary>
    public class RebalancePlan
    {
        /// <summary>
        /// Identifier, prefix rbp_.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// State.
        /// </summary>
        public RebalancePlanStateEnum State { get; set; } = RebalancePlanStateEnum.Planning;

        /// <summary>
        /// How far from the mean fill a volume may be.
        /// </summary>
        public int TolerancePercent { get; set; } = 10;

        /// <summary>
        /// Fill of the emptiest volume before.
        /// </summary>
        public double FillBeforeMinPercent { get; set; } = 0;

        /// <summary>
        /// Fill of the fullest volume before.
        /// </summary>
        public double FillBeforeMaxPercent { get; set; } = 0;

        /// <summary>
        /// Fill of the emptiest volume after every move.
        /// </summary>
        public double FillAfterMinPercent { get; set; } = 0;

        /// <summary>
        /// Fill of the fullest volume after every move.
        /// </summary>
        public double FillAfterMaxPercent { get; set; } = 0;

        /// <summary>
        /// Moves in all.
        /// </summary>
        public long TotalMoves { get; set; } = 0;

        /// <summary>
        /// Moves done.
        /// </summary>
        public long CompletedMoves { get; set; } = 0;

        /// <summary>
        /// Moves that failed.
        /// </summary>
        public long FailedMoves { get; set; } = 0;

        /// <summary>
        /// Bytes to move.
        /// </summary>
        public long TotalBytes { get; set; } = 0;

        /// <summary>
        /// Bytes moved.
        /// </summary>
        public long CompletedBytes { get; set; } = 0;

        /// <summary>
        /// Share that is done, 0 to 100.
        /// </summary>
        public double Progress { get; set; } = 0;

        /// <summary>
        /// The job that executes it.
        /// </summary>
        public string? JobId { get; set; } = null;

        /// <summary>
        /// Why it failed.
        /// </summary>
        public string? Error { get; set; } = null;

        /// <summary>
        /// When it was created.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When it started to move shards.
        /// </summary>
        public DateTime? StartedUtc { get; set; } = null;

        /// <summary>
        /// When it ended.
        /// </summary>
        public DateTime? CompletedUtc { get; set; } = null;

        /// <summary>
        /// When it last changed.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;
    }
}
