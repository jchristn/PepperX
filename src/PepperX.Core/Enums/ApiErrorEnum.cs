namespace PepperX.Core.Enums
{
    /// <summary>
    /// Machine-readable error classification returned in error responses across every protocol surface.
    /// </summary>
    public enum ApiErrorEnum
    {
        /// <summary>
        /// The request was malformed or failed validation. Maps to HTTP 400.
        /// </summary>
        BadRequest,

        /// <summary>
        /// The requested resource does not exist. Maps to HTTP 404.
        /// </summary>
        NotFound,

        /// <summary>
        /// The resource already exists or a concurrent modification conflict occurred. Maps to HTTP 409.
        /// </summary>
        Conflict,

        /// <summary>
        /// A container could not be deleted because it still contains objects. Maps to HTTP 409.
        /// </summary>
        NotEmpty,

        /// <summary>
        /// The payload or a metadata field exceeded a configured size limit. Maps to HTTP 413.
        /// </summary>
        TooLarge,

        /// <summary>
        /// The target extent is being deleted and is no longer readable. Maps to HTTP 410.
        /// </summary>
        Deleting,

        /// <summary>
        /// The operation is not implemented on this protocol surface. Maps to HTTP 501.
        /// </summary>
        NotImplemented,

        /// <summary>
        /// An unexpected server-side error occurred. Maps to HTTP 500.
        /// </summary>
        InternalError,

        /// <summary>
        /// Memory mode: the write would exceed the memory limit and nothing could be evicted. Maps to
        /// HTTP 507.
        /// </summary>
        InsufficientStorage,

        /// <summary>
        /// The operation is not available in the server's current mode (Memory or Durable). Maps to HTTP
        /// 409, or 404 for a mode-specific endpoint.
        /// </summary>
        NotSupportedInMode,

        /// <summary>
        /// The operation would discard data (for example restarting a Memory-mode node) and was not
        /// confirmed. Maps to HTTP 409.
        /// </summary>
        DataLossConfirmationRequired,

        /// <summary>
        /// A structured-value JSON envelope was malformed. Maps to HTTP 400; the message names the problem
        /// and the JSON path.
        /// </summary>
        InvalidValueEnvelope,

        /// <summary>
        /// A data-type command returned a Redis error (for example WRONGTYPE). Maps to HTTP 400; the message
        /// is the Redis error text verbatim.
        /// </summary>
        CommandError,

        /// <summary>
        /// The command is not allowed on the command interface (blocking, pub/sub, connection, server, or
        /// transaction control). Maps to HTTP 400.
        /// </summary>
        CommandNotAllowed,

        /// <summary>
        /// A versioned container was asked to return to unversioned (S3_VERSIONING_PLAN.md D5). Maps to HTTP 400.
        /// </summary>
        InvalidVersioningTransition,

        /// <summary>
        /// The key has no version with the requested version ID (S3 <c>NoSuchVersion</c>). Maps to HTTP 404.
        /// </summary>
        NoSuchVersion,

        /// <summary>
        /// The request is not allowed on its target, for example reading a delete marker by its version ID (S3
        /// <c>MethodNotAllowed</c>). Maps to HTTP 405.
        /// </summary>
        MethodNotAllowed,

        /// <summary>
        /// A conditional read's <c>If-Match</c> or <c>If-Unmodified-Since</c> did not hold, or a conditional write's or
        /// delete's <c>If-Match</c> or <c>If-None-Match</c> does not hold for the key's current object
        /// (S3_IMPROVEMENTS_PLAN.md S12.5, S13; S3 <c>PreconditionFailed</c>). Maps to HTTP 412.
        /// </summary>
        PreconditionFailed,

        /// <summary>
        /// Too few storage nodes answer to write, or to read, this object now. Maps to HTTP 503; retrying may work.
        /// </summary>
        StorageUnavailable,

        /// <summary>
        /// The storage nodes that exist cannot hold a protection policy. Maps to HTTP 409; retrying does not help.
        /// </summary>
        PolicyUnsatisfiable,

        /// <summary>
        /// No snapshot of the container has that name or identifier (404).
        /// </summary>
        SnapshotNotFound,

        /// <summary>
        /// The snapshot is still being taken, failed, or is being deleted, so it cannot be read, cloned, or rolled back to (409).
        /// </summary>
        SnapshotNotReady,

        /// <summary>
        /// The container already keeps <c>Snapshots.MaxPerContainer</c> snapshots (409). Delete one, or raise the setting.
        /// </summary>
        SnapshotLimitReached,

        /// <summary>
        /// Snapshots are turned off on this node (<c>Snapshots.Enabled</c> false) (409).
        /// </summary>
        SnapshotsDisabled,

        /// <summary>
        /// A clone is still copying from the snapshot, so the snapshot cannot be deleted until the copy finishes (409).
        /// </summary>
        CloneInProgress,

        /// <summary>
        /// A clone asked to wait (<c>Wait</c> true) ended Failed (409). The error's context holds the clone record under
        /// <c>Clone</c>; the partly filled container is left in place, so delete it and clone again.
        /// </summary>
        CloneFailed,

        /// <summary>
        /// Writers to the container did not pause within <c>Snapshots.MaxCaptureStallMs</c> in any of
        /// <c>Snapshots.CaptureAttempts</c> attempts, so no snapshot was taken (503, with <c>Retry-After</c>). Retrying can
        /// succeed; so can raising the setting.
        /// </summary>
        CaptureTimeout,

        /// <summary>
        /// A live node of the cluster runs an older PepperX that cannot take part in the operation (409). Upgrade every node,
        /// then retry.
        /// </summary>
        ClusterUpgradeRequired,

        /// <summary>
        /// The key cannot be a file path (400, archive/FILE_PROTOCOLS_PLAN.md F15): an empty part, a leading '/', a '.' or '..' part, a
        /// NUL byte, a part over 255 bytes, a folder that is a file, or content under a key ending in '/'. The error's context
        /// holds <c>Key</c>, <c>Reason</c>, and <c>Part</c>.
        /// </summary>
        InvalidKey,

        /// <summary>
        /// The name already exists in its folder (409). Choose another name, or rename with <c>Replace</c>.
        /// </summary>
        AlreadyExists,

        /// <summary>
        /// A path goes through a file as if it were a folder (409).
        /// </summary>
        NotADirectory,

        /// <summary>
        /// The path is a folder where a file was expected (409).
        /// </summary>
        IsADirectory,

        /// <summary>
        /// The path is a structured value or a link where a file was expected (409).
        /// </summary>
        NotAFile,

        /// <summary>
        /// A folder cannot move into itself or one of its descendants (409).
        /// </summary>
        RenameCycle,

        /// <summary>
        /// A case-insensitive container already holds a name that differs only in case (409, F14).
        /// </summary>
        NameCaseConflict,

        /// <summary>
        /// A byte-range lock conflicts with one another client holds (409, filesystem state routes). The error's context holds
        /// <c>Holder</c>. Retry after the lock is released.
        /// </summary>
        LockConflict,

        /// <summary>
        /// The file is open by a client whose share mode does not allow the access asked for (409). Retry after it is closed.
        /// </summary>
        ShareModeConflict,

        /// <summary>
        /// The file already has the most names a file may have (409).
        /// </summary>
        TooManyLinks,

        /// <summary>
        /// The object ID no longer names anything in the container (404, filesystem API): it was removed or never existed.
        /// Resolve the path again.
        /// </summary>
        StaleObject,

        /// <summary>
        /// The controller's write-back buffer is full (503, with <c>Retry-After</c>). Retry; writes are draining to storage.
        /// </summary>
        WriteBufferFull
    }
}
