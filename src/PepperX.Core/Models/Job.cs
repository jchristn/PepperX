namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Nodes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A unit of background work that outlives the request that started it (archive/FILE_PROTOCOLS_PLAN.md F27): one row of the cluster's
    /// job table, whatever its kind. Folder renames, deferred deletes, scheduled passes, and the storage jobs that keep data
    /// protected are all jobs.
    /// </summary>
    public class Job
    {
        /// <summary>
        /// Identifier, prefix job_.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// The kind, one of the registry's (<c>GET /v1.0/admin/jobs/kinds</c>), for example <c>Backup</c>, <c>Clone</c>,
        /// <c>ContainerDelete</c>, or a storage job kind (<c>Repair</c>, <c>Drain</c>, <c>Reprotect</c>, <c>Rebalance</c>,
        /// <c>OrphanPurge</c>). A string, so that a client keeps working when a server adds kinds.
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
        /// The schedule whose run this is, if any.
        /// </summary>
        public string? ScheduleId { get; set; } = null;

        /// <summary>
        /// What the job is for, unique among the open jobs of its kind: a second request for the same purpose gets the open job
        /// back instead of a new one. Null when the kind does not deduplicate.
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
        /// The container's name, when it still exists.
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
        /// The kind's own parameters and results, a JSON object whose fields each kind documents.
        /// </summary>
        public JsonObject? Payload { get; set; } = null;

        /// <summary>
        /// Where the job resumes, base64, opaque to everyone but its kind's handler. Saved after each batch, so a controller that
        /// takes the job over goes on from the last committed batch.
        /// </summary>
        public string? Cursor { get; set; } = null;

        /// <summary>
        /// What the units of progress count (for example <c>keys</c>, <c>objects</c>, <c>extents</c>, <c>passes</c>).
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
        /// The controller that holds the job's lease.
        /// </summary>
        public string? OwnerNodeId { get; set; } = null;

        /// <summary>
        /// When the owner's lease lapses unless it renews it; another controller may then take the job over.
        /// </summary>
        public DateTime? LeaseExpiresUtc { get; set; } = null;

        /// <summary>
        /// Incremented on every claim: a controller's writes to the job carry the epoch it claimed, so a controller whose lease
        /// lapsed and was taken over cannot write over its successor's progress (fencing).
        /// </summary>
        public long LeaseEpoch { get; set; } = 0;

        /// <summary>
        /// Failed attempts since the job was created or last retried.
        /// </summary>
        public int Attempts { get; set; } = 0;

        /// <summary>
        /// When the job may run next (after a failed attempt, the backoff; after a wait, its delay).
        /// </summary>
        public DateTime NextAttemptUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// The last failure.
        /// </summary>
        public string? Error { get; set; } = null;

        /// <summary>
        /// The last failure's code.
        /// </summary>
        public string? ErrorCode { get; set; } = null;

        /// <summary>
        /// A cancel was asked for while the job ran; its controller stops it after the batch in hand.
        /// </summary>
        public bool CancelRequested { get; set; } = false;

        /// <summary>
        /// Whether an operator may cancel a job of this kind (a folder rename, for one, cannot be left half done).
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

        /// <summary>
        /// A member-wise copy (the payload is shared).
        /// </summary>
        /// <returns>Copy.</returns>
        public Job CloneShallow()
        {
            return (Job)MemberwiseClone();
        }
    }
}
