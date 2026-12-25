namespace PepperX.Sdk.Models
{
    using System;
    using System.Text.Json.Nodes;

    /// <summary>
    /// A unit of background work that outlives the request that started it: a folder rename, a deferred delete, an expiry
    /// sweep, or a data protection job of the storage layer (repair, drain, reprotect, rebalance, orphan purge).
    /// </summary>
    public class Job
    {
        /// <summary>
        /// Identifier, prefix <c>job_</c>.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// The kind, one of the registry's (see <see cref="JobKindInfo"/>): for example <c>Rename</c>, <c>DeferredDelete</c>,
        /// <c>ExpirySweep</c>, <c>Repair</c>, <c>Drain</c>, <c>Reprotect</c>, <c>Rebalance</c>, or <c>OrphanPurge</c>.
        /// </summary>
        public string Kind { get; set; } = String.Empty;

        /// <summary>
        /// State.
        /// </summary>
        public JobStateEnum State { get; set; } = JobStateEnum.Queued;

        /// <summary>
        /// Work with a lower number goes first.
        /// </summary>
        public int Priority { get; set; } = 0;

        /// <summary>
        /// The job that this one is a part of.
        /// </summary>
        public string? ParentJobId { get; set; } = null;

        /// <summary>
        /// The schedule whose run this is (prefix <c>jsc_</c>), if any.
        /// </summary>
        public string? ScheduleId { get; set; } = null;

        /// <summary>
        /// What the job is for, unique among the open jobs of its kind.
        /// </summary>
        public string? PurposeKey { get; set; } = null;

        /// <summary>
        /// The tenant the job belongs to, when it is tenant-scoped.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// The container the job is about, if any.
        /// </summary>
        public string? ContainerId { get; set; } = null;

        /// <summary>
        /// The name of the container, when it still exists.
        /// </summary>
        public string? ContainerName { get; set; } = null;

        /// <summary>
        /// The object the job is about, if any (for a rename, the moved folder; for a deferred delete, the unlinked object).
        /// </summary>
        public long? ObjectId { get; set; } = null;

        /// <summary>
        /// The node the job is about, if any (for a storage job, the storage node).
        /// </summary>
        public string? NodeId { get; set; } = null;

        /// <summary>
        /// The parameters and results of the kind, a JSON object whose fields each kind documents.
        /// </summary>
        public JsonObject? Payload { get; set; } = null;

        /// <summary>
        /// Where the job resumes, opaque to everyone but the handler of its kind.
        /// </summary>
        public string? Cursor { get; set; } = null;

        /// <summary>
        /// What the units of progress count (for example <c>keys</c>, <c>objects</c>, <c>extents</c>).
        /// </summary>
        public string? Unit { get; set; } = null;

        /// <summary>
        /// Units done.
        /// </summary>
        public long UnitsDone { get; set; } = 0;

        /// <summary>
        /// Units in all, or 0 when the kind does not know in advance.
        /// </summary>
        public long UnitsTotal { get; set; } = 0;

        /// <summary>
        /// Bytes done.
        /// </summary>
        public long BytesDone { get; set; } = 0;

        /// <summary>
        /// Bytes in all, or 0 when the kind does not count bytes or does not know in advance.
        /// </summary>
        public long BytesTotal { get; set; } = 0;

        /// <summary>
        /// Fraction done, 0 to 1, from units (or bytes) done and in all; 0 when the total is not known.
        /// </summary>
        public double Progress { get; set; } = 0;

        /// <summary>
        /// The controller that holds the lease of the job.
        /// </summary>
        public string? OwnerNodeId { get; set; } = null;

        /// <summary>
        /// When the lease of the owner lapses unless it renews it; another controller may then take the job over.
        /// </summary>
        public DateTime? LeaseExpiresUtc { get; set; } = null;

        /// <summary>
        /// Incremented on every claim of the job.
        /// </summary>
        public long LeaseEpoch { get; set; } = 0;

        /// <summary>
        /// Failed attempts since the job was created or last retried.
        /// </summary>
        public int Attempts { get; set; } = 0;

        /// <summary>
        /// When the job may run next.
        /// </summary>
        public DateTime NextAttemptUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// The last failure.
        /// </summary>
        public string? Error { get; set; } = null;

        /// <summary>
        /// The code of the last failure.
        /// </summary>
        public string? ErrorCode { get; set; } = null;

        /// <summary>
        /// A cancel was asked for while the job ran; its controller stops it after the batch in hand.
        /// </summary>
        public bool CancelRequested { get; set; } = false;

        /// <summary>
        /// Whether an operator may cancel the job now: its kind can be cancelled and it is not Completed or Cancelled.
        /// </summary>
        public bool Cancellable { get; set; } = false;

        /// <summary>
        /// Created.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// First claimed.
        /// </summary>
        public DateTime? StartedUtc { get; set; } = null;

        /// <summary>
        /// Last changed.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Completed or cancelled.
        /// </summary>
        public DateTime? CompletedUtc { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public Job()
        {
        }
    }
}
