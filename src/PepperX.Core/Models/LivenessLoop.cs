namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// A hosted loop of this controller that is not a job (heartbeats, lease renewal, delivery, eviction, flushing), as it last
    /// reported itself to the liveness registry (archive/FILE_PROTOCOLS_PLAN.md F27).
    /// </summary>
    public class LivenessLoop
    {
        /// <summary>
        /// Name, unique on the controller (for example <c>files.handle-lease</c>).
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// What the loop does.
        /// </summary>
        public string Description { get; set; } = String.Empty;

        /// <summary>
        /// Health.
        /// </summary>
        public LivenessStateEnum State { get; set; } = LivenessStateEnum.Healthy;

        /// <summary>
        /// Milliseconds between ticks the loop expects.
        /// </summary>
        public long ExpectedIntervalMs { get; set; } = 0;

        /// <summary>
        /// When it registered.
        /// </summary>
        public DateTime RegisteredUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When it last ticked, or null.
        /// </summary>
        public DateTime? LastTickUtc { get; set; } = null;

        /// <summary>
        /// Seconds since its last tick (or since it registered, when it never ticked).
        /// </summary>
        public double SecondsSinceTick { get; set; } = 0;

        /// <summary>
        /// Ticks since it registered.
        /// </summary>
        public long Ticks { get; set; } = 0;

        /// <summary>
        /// Ticks that failed.
        /// </summary>
        public long Failures { get; set; } = 0;

        /// <summary>
        /// The last failure's message, cleared by a tick that succeeds.
        /// </summary>
        public string? LastError { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public LivenessLoop()
        {
        }
    }
}
