namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Machine-readable error classification returned by the server.
    /// </summary>
    public enum ApiErrorEnum
    {
        /// <summary>The request was malformed or failed validation (HTTP 400).</summary>
        BadRequest,

        /// <summary>The requested resource does not exist (HTTP 404).</summary>
        NotFound,

        /// <summary>The resource already exists or a concurrent modification occurred (HTTP 409).</summary>
        Conflict,

        /// <summary>A container could not be deleted because it still holds objects (HTTP 409).</summary>
        NotEmpty,

        /// <summary>A payload or metadata field exceeded a configured limit (HTTP 413).</summary>
        TooLarge,

        /// <summary>The target object is being deleted (HTTP 410).</summary>
        Deleting,

        /// <summary>The operation is not implemented on this surface (HTTP 501).</summary>
        NotImplemented,

        /// <summary>An unexpected server-side error occurred (HTTP 500).</summary>
        InternalError,

        /// <summary>Memory mode: the memory limit is reached and nothing can be evicted (507).</summary>
        InsufficientStorage,

        /// <summary>The operation is not available in the node's mode (409): backups or rehydrate in Memory mode,
        /// or changing memory settings on a Durable node.</summary>
        NotSupportedInMode,

        /// <summary>The operation discards data and needs explicit confirmation (409).</summary>
        DataLossConfirmationRequired,

        /// <summary>A value envelope is malformed; the message names the problem and its JSON path (400).</summary>
        InvalidValueEnvelope,

        /// <summary>A command returned a Redis error; the message is the Redis text verbatim (400).</summary>
        CommandError,

        /// <summary>The command is not allowed on the command interface, for example a blocking command (400).</summary>
        CommandNotAllowed,

        /// <summary>Authentication failed or is missing; returned by PepperX.Warden (401).</summary>
        NotAuthorized,

        /// <summary>Too many failed authentication attempts; returned by PepperX.Warden with Retry-After (429).</summary>
        TooManyRequests,

        /// <summary>The principal is authenticated but not permitted; returned by PepperX.Warden (403).</summary>
        Forbidden,

        /// <summary>A versioned container cannot return to <c>Unversioned</c>; it can only be suspended (400).</summary>
        InvalidVersioningTransition,

        /// <summary>The key has no version with the requested version ID (404).</summary>
        NoSuchVersion,

        /// <summary>The version ID names a delete marker, which has no content to read or restore (405).</summary>
        MethodNotAllowed,

        /// <summary>A conditional read's <c>If-Match</c> or <c>If-Unmodified-Since</c>, or a conditional write's
        /// <c>If-None-Match: *</c> or <c>If-Match</c>, did not hold (412).</summary>
        PreconditionFailed,

        /// <summary>Too few storage nodes answer to write, or to read, this object now; retrying may work (503).</summary>
        StorageUnavailable,

        /// <summary>The storage nodes that exist cannot hold a protection policy; retrying does not help (409).</summary>
        PolicyUnsatisfiable,

        /// <summary>The container has no snapshot with that name or identifier (404).</summary>
        SnapshotNotFound,

        /// <summary>The snapshot is still being captured, or failed; only a ready snapshot can be read or used (409).</summary>
        SnapshotNotReady,

        /// <summary>The container already keeps <c>Snapshots.MaxPerContainer</c> snapshots; delete one first (409).</summary>
        SnapshotLimitReached,

        /// <summary>Snapshots are turned off on this node (<c>Snapshots.Enabled</c> false) (409).</summary>
        SnapshotsDisabled,

        /// <summary>A clone is still copying from the snapshot, so it cannot be deleted yet (409).</summary>
        CloneInProgress,

        /// <summary>A clone created with <c>Wait</c> true finished copying in state <c>Failed</c>, leaving a partial
        /// container (409). The error's <c>Context</c> holds the clone record under <c>Clone</c>; the SDK throws
        /// <see cref="PepperX.Sdk.CloneFailedException"/>, whose <c>Clone</c> carries it. Delete the partial container
        /// and clone again.</summary>
        CloneFailed,

        /// <summary>Writers to the container did not pause within <c>Snapshots.MaxCaptureStallMs</c>, so the snapshot
        /// could not fix its instant (503, with <c>Retry-After</c>). Retryable: try again, or raise
        /// <c>Snapshots.MaxCaptureStallMs</c>.</summary>
        CaptureTimeout,

        /// <summary>An older node in the cluster refuses the operation; upgrade every node first (409). Retrying does
        /// not help until the cluster is upgraded.</summary>
        ClusterUpgradeRequired,

        /// <summary>The key cannot be a file path (400): an empty part, a leading '/', a '.' or '..' part, a NUL byte,
        /// a part over 255 bytes, a folder that is a file, or content under a key ending in '/'. The error's
        /// <c>Context</c> holds <c>Key</c>, <c>Reason</c>, and <c>Part</c>; the SDK throws
        /// <see cref="PepperX.Sdk.InvalidKeyException"/>, which carries them.</summary>
        InvalidKey,

        /// <summary>The name already exists in its folder (409). Choose another name, or rename with
        /// <c>Replace</c>.</summary>
        AlreadyExists,

        /// <summary>A path goes through a file as if it were a folder (409).</summary>
        NotADirectory,

        /// <summary>The path is a folder where a file was expected (409).</summary>
        IsADirectory,

        /// <summary>The path is a structured value or a link where a file was expected (409).</summary>
        NotAFile,

        /// <summary>A folder cannot move into itself or one of its descendants (409).</summary>
        RenameCycle,

        /// <summary>A case-insensitive container already holds a name that differs only in case (409).</summary>
        NameCaseConflict,

        /// <summary>A file protocol client holds a byte-range lock that overlaps (409). The error's <c>Context</c> holds
        /// <c>Holder</c>; the SDK throws <see cref="PepperX.Sdk.LockConflictException"/>, which carries it. Retry after the
        /// lock is released.</summary>
        LockConflict,

        /// <summary>A file protocol client has the file open in a way that does not allow this access (409). Retry after it
        /// is closed.</summary>
        ShareModeConflict,

        /// <summary>The object already has the most names it may have (<c>Files.MaxLinkCount</c>) (409).</summary>
        TooManyLinks,

        /// <summary>The object ID no longer names anything in the container (404). Resolve the path again.</summary>
        StaleObject,

        /// <summary>The controller's write-back buffer is full (503, with <c>Retry-After</c>). Retryable: writes are
        /// draining to storage.</summary>
        WriteBufferFull
    }
}
