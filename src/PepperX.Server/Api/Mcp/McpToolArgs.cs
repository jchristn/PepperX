namespace PepperX.Server.Api.Mcp
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Serialization;

    /// <summary>
    /// Flexible, typed argument bag bound from an MCP tool call's input. Each tool reads the fields relevant
    /// to it; unrelated fields remain null. This keeps tool handlers off raw JSON DOM navigation.
    /// </summary>
    public class McpToolArgs
    {
        #region Public-Members

        /// <summary>Container name.</summary>
        public string? Container { get; set; } = null;

        /// <summary>Object key; <c>""</c> is the empty key, which only the command tools accept (D40).</summary>
        [JsonConverter(typeof(RedisKeyJsonConverter))]
        public string? Key { get; set; } = null;

        /// <summary>Object key bytes in standard or URL-safe base64, for a key that is not valid UTF-8 (M24.6).</summary>
        public string? KeyBase64 { get; set; } = null;

        /// <summary>New container name (for create).</summary>
        public string? Name { get; set; } = null;

        /// <summary>Content type (for write).</summary>
        public string? ContentType { get; set; } = null;

        /// <summary>Base64 payload (for write and read).</summary>
        public string? DataBase64 { get; set; } = null;

        /// <summary>Labels (for write).</summary>
        public List<string>? Labels { get; set; } = null;

        /// <summary>Tags (for write and container tags).</summary>
        public Dictionary<string, string>? Tags { get; set; } = null;

        /// <summary>Freeform metadata object (for write).</summary>
        public object? Object { get; set; } = null;

        /// <summary>File attributes to change (for update metadata, FP1.6): mode, uid, gid, accessedUtc, modifiedUtc, dosAttributes.</summary>
        public PepperX.Core.Models.FileAttributes? FileAttributes { get; set; } = null;

        /// <summary>Whether to fail if the key exists (for write).</summary>
        public bool NoOverwrite { get; set; } = false;

        /// <summary>Whether to force-delete a non-empty container.</summary>
        public bool Force { get; set; } = false;

        /// <summary>Maximum results (for enumeration).</summary>
        public int? MaxResults { get; set; } = null;

        /// <summary>Continuation token from a previous page (for enumeration).</summary>
        public string? ContinuationToken { get; set; } = null;

        /// <summary>Key or name prefix filter (for enumeration).</summary>
        public string? Prefix { get; set; } = null;

        /// <summary>Label filter (for enumeration).</summary>
        public List<string>? LabelsFilter { get; set; } = null;

        /// <summary>Tag filter (for enumeration).</summary>
        public Dictionary<string, string>? TagsFilter { get; set; } = null;

        /// <summary>Container names to restrict a cross-container search.</summary>
        public List<string>? Containers { get; set; } = null;

        /// <summary>Container names to enumerate (container enumeration), at most 1000.</summary>
        public List<string>? Names { get; set; } = null;

        /// <summary>pepperx_file_delete: paths of the files and folders to delete.</summary>
        public List<string>? Paths { get; set; } = null;

        /// <summary>pepperx_file_delete_read and pepperx_file_delete_cancel: the delete's job ID.</summary>
        public string? JobId { get; set; } = null;

        /// <summary>Time-to-live in whole seconds (greater than zero) for a write or an expiry change.</summary>
        public long? TtlSeconds { get; set; } = null;

        /// <summary>Absolute UTC expiry for a write or an expiry change.</summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>When true, the written object never expires, overriding the container default TTL.</summary>
        public bool NoExpiry { get; set; } = false;

        /// <summary>Condition for an expiry change: Always, IfNoExpiry, IfHasExpiry, IfGreater, or IfLess.</summary>
        public string? Condition { get; set; } = null;

        /// <summary>Container default time-to-live in seconds, or null to clear it.</summary>
        public long? DefaultTtlSeconds { get; set; } = null;

        /// <summary>Structured value type for an object write (Hash, List, Set, SortedSet, Stream, ...).</summary>
        public string? ValueType { get; set; } = null;

        /// <summary>Structured value for an object write: the whole envelope, or with ValueType its inner Value.</summary>
        public object? Value { get; set; } = null;

        /// <summary>Members to skip when reading a structured value.</summary>
        public long? Offset { get; set; } = null;

        /// <summary>Members to return when reading a structured value.</summary>
        public long? Count { get; set; } = null;

        /// <summary>Command name for pepperx_command.</summary>
        public string? Command { get; set; } = null;

        /// <summary>Command arguments (strings or numbers) for pepperx_command.</summary>
        public List<object?>? Arguments { get; set; } = null;

        /// <summary>Utf8 or Base64, for string arguments of pepperx_command.</summary>
        public string? ArgumentEncoding { get; set; } = null;

        /// <summary>Watched keys for pepperx_transaction.</summary>
        public List<PepperX.Core.Requests.TransactionWatch>? Watch { get; set; } = null;

        /// <summary>Commands for pepperx_transaction.</summary>
        public List<PepperX.Core.Requests.CommandRequest>? Commands { get; set; } = null;
        /// <summary>Backup identifier (backup tools).</summary>
        public string? BackupId { get; set; } = null;

        /// <summary>Snapshot name or identifier (snapshot tools).</summary>
        public string? Snapshot { get; set; } = null;

        /// <summary>Keys to restore, as UTF-8 text (pepperx_snapshot_restore).</summary>
        public List<string>? Keys { get; set; } = null;

        /// <summary>Keys to restore, base64-encoded (pepperx_snapshot_restore).</summary>
        public List<string>? KeysBase64 { get; set; } = null;

        /// <summary>Restore every object of the snapshot (pepperx_snapshot_restore).</summary>
        public bool All { get; set; } = false;

        /// <summary>Replace keys that exist in the target, or null for the default, true (pepperx_snapshot_restore).</summary>
        public bool? Overwrite { get; set; } = null;

        /// <summary>Schedule name or identifier (pepperx_snapshot_schedule_read, pepperx_job_schedule_update, pepperx_job_schedule_run).</summary>
        public string? Schedule { get; set; } = null;

        /// <summary>Keep the implicit snapshot of a clone of the live container (pepperx_clone_create).</summary>
        public bool KeepSnapshot { get; set; } = false;

        /// <summary>Wait for a clone's copy to finish (pepperx_clone_create).</summary>
        public bool Wait { get; set; } = false;

        /// <summary>Description of a new snapshot (snapshot tools).</summary>
        public string? Description { get; set; } = null;

        /// <summary>Days to keep a new backup, or null for the node default (backup tools).</summary>
        public int? RetentionDays { get; set; } = null;

        /// <summary>Container to restore into (backup tools).</summary>
        public string? TargetContainer { get; set; } = null;

        /// <summary>Container of a whole-node backup to restore (backup tools).</summary>
        public string? SourceContainer { get; set; } = null;

        /// <summary>Delete every object in each restored container first (backup tools).</summary>
        public bool ClearTarget { get; set; } = false;

        /// <summary>Memory limit in bytes (pepperx_memory_update).</summary>
        public long? MaxMemoryBytes { get; set; } = null;

        /// <summary>Eviction policy by Redis name (pepperx_memory_update).</summary>
        public string? EvictionPolicy { get; set; } = null;

        /// <summary>Keys sampled per eviction (pepperx_memory_update).</summary>
        public int? EvictionSampleSize { get; set; } = null;

        /// <summary>
        /// Object version ID (S3_VERSIONING_PLAN.md V10): a version ID from a listing or a write, or <c>null</c> (the
        /// string) for the null version.
        /// </summary>
        public string? VersionId { get; set; } = null;

        /// <summary>
        /// Requested versioning state: <c>Enabled</c> or <c>Suspended</c>.
        /// </summary>
        public string? State { get; set; } = null;

        /// <summary>
        /// Cluster members: only those with this role.
        /// </summary>
        public string? Role { get; set; } = null;

        /// <summary>
        /// Storage jobs and jobs: only those of this kind.
        /// </summary>
        public string? Kind { get; set; } = null;

        /// <summary>
        /// Storage lists: records to skip.
        /// </summary>
        public int? Skip { get; set; } = null;

        /// <summary>
        /// Version listing delimiter.
        /// </summary>
        public string? Delimiter { get; set; } = null;

        /// <summary>
        /// Version listing key marker (the previous page's NextKeyMarker).
        /// </summary>
        public string? KeyMarker { get; set; } = null;

        /// <summary>
        /// Version listing version ID marker (the previous page's NextVersionIdMarker).
        /// </summary>
        public string? VersionIdMarker { get; set; } = null;

        /// <summary>
        /// Retention: days after which a noncurrent version is removed, or null.
        /// </summary>
        public int? NoncurrentVersionExpirationDays { get; set; } = null;

        /// <summary>
        /// Retention: newest noncurrent versions of each key always kept, or null.
        /// </summary>
        public int? NewerNoncurrentVersions { get; set; } = null;

        /// <summary>
        /// Retention: remove a delete marker that is the only version left of its key.
        /// </summary>
        public bool ExpiredObjectDeleteMarkerCleanup { get; set; } = false;

        /// <summary>
        /// Backups: keep every version and delete marker of a versioned container.
        /// </summary>
        public bool IncludeVersions { get; set; } = false;

        /// <summary>
        /// pepperx_object_write: user metadata of a string (S3 <c>x-amz-meta-*</c>), or null.
        /// </summary>
        public Dictionary<string, string>? UserMetadata { get; set; } = null;

        /// <summary>
        /// pepperx_object_write: <c>Content-Disposition</c> of a string, or null.
        /// </summary>
        public string? ContentDisposition { get; set; } = null;

        /// <summary>
        /// pepperx_object_write: <c>Content-Encoding</c> of a string, or null.
        /// </summary>
        public string? ContentEncoding { get; set; } = null;

        /// <summary>
        /// pepperx_object_write: <c>Content-Language</c> of a string, or null.
        /// </summary>
        public string? ContentLanguage { get; set; } = null;

        /// <summary>
        /// pepperx_object_write: <c>Cache-Control</c> of a string, or null.
        /// </summary>
        public string? CacheControl { get; set; } = null;

        /// <summary>
        /// pepperx_object_write: the <c>Expires</c> header of a string, stored verbatim (not the object's expiry), or
        /// null.
        /// </summary>
        public string? ExpiresHeader { get; set; } = null;

        /// <summary>
        /// Jobs: the job identifier (pepperx_job_get, pepperx_job_cancel, pepperx_job_retry).
        /// </summary>
        public string? Id { get; set; } = null;

        /// <summary>
        /// Jobs: only the jobs that this job started (pepperx_job_list).
        /// </summary>
        public string? ParentJobId { get; set; } = null;

        /// <summary>
        /// Jobs: only the jobs that this schedule enqueued (pepperx_job_list).
        /// </summary>
        public string? ScheduleId { get; set; } = null;

        /// <summary>
        /// Job schedules: turn the schedule on or off, or null to leave it (pepperx_job_schedule_update).
        /// </summary>
        public bool? Enabled { get; set; } = null;

        /// <summary>
        /// Job schedules: the new interval in seconds, or null (pepperx_job_schedule_update).
        /// </summary>
        public int? IntervalSeconds { get; set; } = null;

        /// <summary>
        /// Job schedules: the new cron expression, or null (pepperx_job_schedule_update).
        /// </summary>
        public string? Cron { get; set; } = null;

        /// <summary>
        /// Job schedules: return the schedule to its defaults (pepperx_job_schedule_update).
        /// </summary>
        public bool Reset { get; set; } = false;

        /// <summary>
        /// pepperx_file_hold_list: Nfs or Smb.
        /// </summary>
        public string? Protocol { get; set; } = null;

        /// <summary>
        /// pepperx_file_hold_list, pepperx_file_hold_release: the client that holds.
        /// </summary>
        public string? ClientId { get; set; } = null;

        /// <summary>
        /// pepperx_file_hold_release: why, for the log.
        /// </summary>
        public string? Reason { get; set; } = null;

        /// <summary>
        /// File tools (FP6.5): a path relative to the container root.
        /// </summary>
        public string? Path { get; set; } = null;

        /// <summary>
        /// pepperx_file_list: add attributes to each entry (default true).
        /// </summary>
        public bool? IncludeAttributes { get; set; } = null;

        /// <summary>
        /// pepperx_file_stat: follow links in the path.
        /// </summary>
        public bool FollowSymlinks { get; set; } = false;

        /// <summary>
        /// pepperx_file_read: auto, text, or base64.
        /// </summary>
        public string? Encoding { get; set; } = null;

        /// <summary>
        /// pepperx_file_write: content as UTF-8 text.
        /// </summary>
        public string? Text { get; set; } = null;

        /// <summary>
        /// pepperx_file_write: create missing folders.
        /// </summary>
        public bool CreateParents { get; set; } = false;

        /// <summary>
        /// pepperx_file_write: permissions for a new file, an octal string such as 0644.
        /// </summary>
        public string? Mode { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate empty tool arguments.
        /// </summary>
        public McpToolArgs()
        {
        }

        #endregion
    }
}
