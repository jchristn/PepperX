namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Container snapshots and clones: take, list, read, and delete snapshots; list and read their objects; roll back,
    /// restore, and clone; read clone progress (or wait for it with <see cref="WaitForCloneAsync"/>), lineage, and
    /// snapshot space; manage snapshot schedules. Snapshots work in Durable and Memory modes. See the Snapshots section
    /// of docs/REST_API.md.
    /// </summary>
    public sealed partial class PepperXRestClient
    {
        #region Public-Methods-Snapshots

        /// <summary>
        /// Take a snapshot of a container: a read-only view of it at one instant. No payload is copied. Returns once the
        /// snapshot is ready.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="request">Name, description, and expiry; null for a generated name that never expires.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The ready snapshot.</returns>
        /// <exception cref="PepperXException">The name is taken or invalid, the container keeps the most snapshots
        /// allowed (<see cref="ApiErrorEnum.SnapshotLimitReached"/>), snapshots are disabled
        /// (<see cref="ApiErrorEnum.SnapshotsDisabled"/>), writers did not pause within
        /// <c>Snapshots.MaxCaptureStallMs</c> (<see cref="ApiErrorEnum.CaptureTimeout"/>, 503: retry), or an older node
        /// refuses it (<see cref="ApiErrorEnum.ClusterUpgradeRequired"/>).</exception>
        /// <exception cref="NotSupportedInModeException">The node has no metadata database to keep snapshots in.</exception>
        public async Task<Snapshot> CreateSnapshotAsync(string container, SnapshotCreateRequest? request = null, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, SnapshotsPath(container)) { Content = JsonBody(request ?? new SnapshotCreateRequest()) })
            {
                return await SendAsync<Snapshot>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// List a container's snapshots, newest first, including those of a deleted container that had this name.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="request">Paging and kind; null for the first 100.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of snapshots.</returns>
        public async Task<EnumerationResult<Snapshot>> ListSnapshotsAsync(string container, SnapshotListRequest? request = null, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, SnapshotsPath(container) + SnapshotListQuery(request ?? new SnapshotListRequest())))
            {
                return await SendAsync<EnumerationResult<Snapshot>>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// List every container's snapshots, newest first, including those of deleted containers.
        /// </summary>
        /// <param name="request">Paging and kind; null for the first 100.</param>
        /// <param name="containers">Only snapshots of these container names (at most 1000), or null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of snapshots.</returns>
        public async Task<EnumerationResult<Snapshot>> ListAllSnapshotsAsync(SnapshotListRequest? request = null, IEnumerable<string>? containers = null, CancellationToken token = default)
        {
            string path = Path("/v1.0/snapshots") + SnapshotListQuery(request ?? new SnapshotListRequest());
            if (containers != null)
            {
                string joined = String.Join(",", containers);
                if (joined.Length > 0) path += "&containers=" + Escape(joined);
            }
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, path))
            {
                return await SendAsync<EnumerationResult<Snapshot>>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read a container's snapshot by name or identifier.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="snapshot">Snapshot name or identifier (<c>snp_</c>...).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The snapshot, or null when it does not exist.</returns>
        public async Task<Snapshot?> ReadSnapshotAsync(string container, string snapshot, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, SnapshotPath(container, snapshot)))
            {
                return await SendOrNullAsync<Snapshot>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read a snapshot by identifier, whatever container it is of.
        /// </summary>
        /// <param name="id">Snapshot identifier (<c>snp_</c>...).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The snapshot, or null when it does not exist.</returns>
        public async Task<Snapshot?> ReadSnapshotByIdAsync(string id, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, Path("/v1.0/snapshots/" + Escape(RequireText(id, nameof(id))))))
            {
                return await SendOrNullAsync<Snapshot>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Delete a container's snapshot. Payloads only it held are reclaimed.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="snapshot">Snapshot name or identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when deleted; false when it did not exist.</returns>
        /// <exception cref="PepperXException">A clone is still copying from it (<see cref="ApiErrorEnum.CloneInProgress"/>).</exception>
        public Task<bool> DeleteSnapshotAsync(string container, string snapshot, CancellationToken token = default)
        {
            return DeleteOrFalseAsync(SnapshotPath(container, snapshot), token);
        }

        /// <summary>
        /// Delete a snapshot by identifier.
        /// </summary>
        /// <param name="id">Snapshot identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when deleted; false when it did not exist.</returns>
        /// <exception cref="PepperXException">A clone is still copying from it (<see cref="ApiErrorEnum.CloneInProgress"/>).</exception>
        public Task<bool> DeleteSnapshotByIdAsync(string id, CancellationToken token = default)
        {
            return DeleteOrFalseAsync(Path("/v1.0/snapshots/" + Escape(RequireText(id, nameof(id)))), token);
        }

        /// <summary>
        /// List a snapshot's objects in key order. Objects whose absolute expiry has passed are left out.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="snapshot">Snapshot name or identifier.</param>
        /// <param name="request">Paging, prefix, and whether to list versions; null for the first 100 current objects.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of object records.</returns>
        /// <exception cref="PepperXException">The snapshot does not exist (404) or is not ready (<see cref="ApiErrorEnum.SnapshotNotReady"/>).</exception>
        public async Task<EnumerationResult<SnapshotObjectRecord>> ListSnapshotObjectsAsync(string container, string snapshot, SnapshotObjectListRequest? request = null, CancellationToken token = default)
        {
            request ??= new SnapshotObjectListRequest();
            string path = SnapshotPath(container, snapshot) + "/objects" + PagingQuery(request.MaxResults, request.Skip, request.ContinuationToken);
            if (!String.IsNullOrEmpty(request.Prefix)) path += "&prefix=" + Escape(request.Prefix);
            if (request.IncludeVersions) path += "&includeVersions=true";
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, path))
            {
                return await SendAsync<EnumerationResult<SnapshotObjectRecord>>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read an object as a snapshot holds it. A string returns its bytes; a structured value its JSON value envelope.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="snapshot">Snapshot name or identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">A noncurrent version the snapshot holds, or null for the current object.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload and its headers, or null when the snapshot or the key does not exist.</returns>
        /// <exception cref="MethodNotAllowedException"><paramref name="versionId"/> names a delete marker (405).</exception>
        public async Task<ObjectReadResult?> ReadSnapshotObjectAsync(string container, string snapshot, string key, string? versionId = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, SnapshotPath(container, snapshot) + "/object?" + PepperXKey.QueryParameter(key) + VersionQuery(versionId)))
            using (HttpResponseMessage response = await SendRawAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
            {
                return await ReadResultAsync(response, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read the record of an object in a snapshot, without its payload.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="snapshot">Snapshot name or identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">A noncurrent version the snapshot holds, or null for the current object.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null when the snapshot or the key does not exist.</returns>
        public async Task<SnapshotObjectRecord?> ReadSnapshotObjectMetadataAsync(string container, string snapshot, string key, string? versionId = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, SnapshotPath(container, snapshot) + "/object/metadata?" + PepperXKey.QueryParameter(key) + VersionQuery(versionId)))
            {
                return await SendOrNullAsync<SnapshotObjectRecord>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Show what a rollback to a snapshot would do now, changing nothing: the counts, and up to 1000 of the keys it would
        /// restore or delete. Writers go on, so a rollback made later can differ.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="snapshot">Snapshot name or identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result, with <see cref="SnapshotRollbackResult.DryRun"/> true.</returns>
        public async Task<SnapshotRollbackResult> PreviewSnapshotRollbackAsync(string container, string snapshot, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, SnapshotPath(container, snapshot) + "/rollback/preview"))
            {
                return await SendAsync<SnapshotRollbackResult>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Make a container match a snapshot of it: keys the snapshot holds get its value, keys it does not hold are
        /// deleted, unchanged keys are left alone. By default a safety snapshot is taken first, so the rollback can be
        /// undone by rolling back to it.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="snapshot">Snapshot name or identifier.</param>
        /// <param name="request">Whether to take a safety snapshot, and its name; null takes one with a generated name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The rollback result. A 200 does not mean every key was rolled back: check
        /// <see cref="SnapshotRollbackResult.Succeeded"/> or <see cref="SnapshotRollbackResult.Failed"/>.</returns>
        /// <exception cref="PepperXException">The snapshot was taken of an earlier container with this name (400; use
        /// <see cref="RestoreSnapshotAsync"/>), does not exist (404), or is not ready (409).</exception>
        public async Task<SnapshotRollbackResult> RollbackSnapshotAsync(string container, string snapshot, SnapshotRollbackRequest? request = null, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, SnapshotPath(container, snapshot) + "/rollback") { Content = JsonBody(request ?? new SnapshotRollbackRequest()) })
            {
                return await SendAsync<SnapshotRollbackResult>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Restore some or all of a snapshot's current objects, into its container or into another one. The request must
        /// name <see cref="SnapshotRestoreRequest.Keys"/>, <see cref="SnapshotRestoreRequest.KeysBase64"/>, or
        /// <see cref="SnapshotRestoreRequest.Prefix"/>, or set <see cref="SnapshotRestoreRequest.All"/>; to make the
        /// container match the snapshot, use <see cref="RollbackSnapshotAsync"/> instead.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="snapshot">Snapshot name or identifier.</param>
        /// <param name="request">Keys (at most 1000), a prefix, or All; the target; and whether to overwrite. Null sends an
        /// empty request, which the server refuses (400).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The restore result. A 200 does not mean every key was restored: check
        /// <see cref="SnapshotRestoreResult.Succeeded"/> or <see cref="SnapshotRestoreResult.Failed"/>.</returns>
        /// <exception cref="PepperXException">The request names no keys, no prefix, and not All (400).</exception>
        public async Task<SnapshotRestoreResult> RestoreSnapshotAsync(string container, string snapshot, SnapshotRestoreRequest? request = null, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, SnapshotPath(container, snapshot) + "/restore") { Content = JsonBody(request ?? new SnapshotRestoreRequest()) })
            {
                return await SendAsync<SnapshotRestoreResult>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Create a new container as an independent full copy of a snapshot. Returns at once with the clone in state
        /// <see cref="CloneStateEnum.Copying"/>, or with <see cref="CloneCreateRequest.Wait"/> once the copy finishes.
        /// Prefer returning at once and calling <see cref="WaitForCloneAsync"/>: a long copy outlasts the HTTP timeout.
        /// </summary>
        /// <param name="container">Container the snapshot was taken of.</param>
        /// <param name="snapshot">Snapshot name or identifier.</param>
        /// <param name="request">Name of the new container (required), and whether to wait.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The clone record.</returns>
        /// <exception cref="PepperXException">A container with that name exists (409), or the name is missing (400).</exception>
        /// <exception cref="CloneFailedException">With <see cref="CloneCreateRequest.Wait"/>, the copy failed
        /// (<see cref="ApiErrorEnum.CloneFailed"/>, 409); delete the partial container.</exception>
        public async Task<CloneRecord> CloneSnapshotAsync(string container, string snapshot, CloneCreateRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, SnapshotPath(container, snapshot) + "/clone") { Content = JsonBody(request) })
            {
                return await SendAsync<CloneRecord>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Create a new container as an independent full copy of a container now. An implicit snapshot fixes the
        /// instant and is deleted when the copy finishes, unless <see cref="CloneCreateRequest.KeepSnapshot"/>. Prefer
        /// returning at once and calling <see cref="WaitForCloneAsync"/>.
        /// </summary>
        /// <param name="container">Source container.</param>
        /// <param name="request">Name of the new container (required), KeepSnapshot, and whether to wait.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The clone record.</returns>
        /// <exception cref="PepperXException">A container with that name exists (409), the name is missing (400), or
        /// writers did not pause for the implicit snapshot (<see cref="ApiErrorEnum.CaptureTimeout"/>, 503: retry).</exception>
        /// <exception cref="CloneFailedException">With <see cref="CloneCreateRequest.Wait"/>, the copy failed
        /// (<see cref="ApiErrorEnum.CloneFailed"/>, 409); delete the partial container.</exception>
        public async Task<CloneRecord> CloneContainerAsync(string container, CloneCreateRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, ContainerSubPath(container, "/clone")) { Content = JsonBody(request) })
            {
                return await SendAsync<CloneRecord>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read the clone record of a container made by a clone: its source, state, and progress.
        /// </summary>
        /// <param name="container">Clone container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The clone record, or null when the container does not exist or is not a clone.</returns>
        public async Task<CloneRecord?> ReadCloneAsync(string container, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, ContainerSubPath(container, "/clone")))
            {
                return await SendOrNullAsync<CloneRecord>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Wait for a clone's copy to finish, polling <see cref="ReadCloneAsync"/> (<c>GET .../clone</c>). This is the
        /// recommended way to wait for a clone: create it without <see cref="CloneCreateRequest.Wait"/>, then call this.
        /// </summary>
        /// <param name="container">Clone container (the new container).</param>
        /// <param name="pollInterval">Time between reads; null for 1 second.</param>
        /// <param name="timeout">How long to wait; null for 30 minutes, <see cref="Timeout.InfiniteTimeSpan"/> for no
        /// limit.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The clone record in state <see cref="CloneStateEnum.Ready"/>.</returns>
        /// <exception cref="CloneFailedException">The copy failed; <see cref="CloneFailedException.Clone"/> carries the
        /// record and its error. Delete the partial container.</exception>
        /// <exception cref="CloneWaitTimeoutException">The clone was still copying when the timeout passed. The copy keeps
        /// running on the server.</exception>
        /// <exception cref="PepperXException">The container does not exist or is not a clone
        /// (<see cref="ApiErrorEnum.NotFound"/>, 404).</exception>
        public async Task<CloneRecord> WaitForCloneAsync(string container, TimeSpan? pollInterval = null, TimeSpan? timeout = null, CancellationToken token = default)
        {
            RequireText(container, nameof(container));
            TimeSpan poll = pollInterval ?? TimeSpan.FromSeconds(1);
            TimeSpan limit = timeout ?? TimeSpan.FromMinutes(30);
            if (poll <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(pollInterval), "The poll interval must be positive.");
            if (limit < TimeSpan.Zero && limit != Timeout.InfiniteTimeSpan) throw new ArgumentOutOfRangeException(nameof(timeout), "The timeout must not be negative.");

            DateTime started = DateTime.UtcNow;
            while (true)
            {
                CloneRecord? clone = await ReadCloneAsync(container, token).ConfigureAwait(false);
                if (clone == null) throw new PepperXException(ApiErrorEnum.NotFound, 404, "Container '" + container + "' does not exist or is not a clone.");
                if (clone.State == CloneStateEnum.Ready) return clone;
                if (clone.State == CloneStateEnum.Failed) throw new CloneFailedException(clone);

                TimeSpan delay = poll;
                if (limit != Timeout.InfiniteTimeSpan)
                {
                    TimeSpan left = limit - (DateTime.UtcNow - started);
                    if (left <= TimeSpan.Zero) throw new CloneWaitTimeoutException(container, clone, limit);
                    if (left < delay) delay = left;
                }
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read how a container's space divides: live bytes, bytes only its snapshots hold, and bytes they share with live data.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The space, or null when the container does not exist.</returns>
        public async Task<ContainerSnapshotSpace?> ReadSnapshotSpaceAsync(string container, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, ContainerSubPath(container, "/snapshot-space")))
            {
                return await SendOrNullAsync<ContainerSnapshotSpace>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read a container's lineage: what it was cloned from, and the clones made from it.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The lineage, or null when the container does not exist.</returns>
        public async Task<ContainerLineage?> ReadLineageAsync(string container, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, ContainerSubPath(container, "/lineage")))
            {
                return await SendOrNullAsync<ContainerLineage>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// List a container's snapshot schedules by name.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="request">Paging; null for the first 100.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of schedules.</returns>
        public async Task<EnumerationResult<SnapshotSchedule>> ListSnapshotSchedulesAsync(string container, SnapshotScheduleListRequest? request = null, CancellationToken token = default)
        {
            request ??= new SnapshotScheduleListRequest();
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, ContainerSubPath(container, "/snapshot-schedules") + PagingQuery(request.MaxResults, request.Skip, request.ContinuationToken)))
            {
                return await SendAsync<EnumerationResult<SnapshotSchedule>>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Create or replace a snapshot schedule.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="schedule">Schedule name.</param>
        /// <param name="request">Cron (required), keep rules, and whether it is enabled.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The schedule, with its next run.</returns>
        /// <exception cref="PepperXException">The cron expression or a keep rule is invalid (400).</exception>
        public async Task<SnapshotSchedule> PutSnapshotScheduleAsync(string container, string schedule, SnapshotScheduleRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Put, SchedulePath(container, schedule)) { Content = JsonBody(request) })
            {
                return await SendAsync<SnapshotSchedule>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Show which of a schedule's snapshots its next run would keep and delete if it were saved as given. Saves nothing;
        /// the schedule need not exist yet.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="schedule">Schedule name.</param>
        /// <param name="request">The schedule as for <see cref="PutSnapshotScheduleAsync"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The preview.</returns>
        /// <exception cref="PepperXException">The cron expression or a keep rule is invalid (400).</exception>
        public async Task<SnapshotSchedulePreview> PreviewSnapshotScheduleAsync(string container, string schedule, SnapshotScheduleRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, SchedulePath(container, schedule) + "/preview") { Content = JsonBody(request) })
            {
                return await SendAsync<SnapshotSchedulePreview>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read a snapshot schedule, with its next and last run.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="schedule">Schedule name or identifier (<c>sch_</c>...).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The schedule, or null when it does not exist.</returns>
        public async Task<SnapshotSchedule?> ReadSnapshotScheduleAsync(string container, string schedule, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, SchedulePath(container, schedule)))
            {
                return await SendOrNullAsync<SnapshotSchedule>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Delete a snapshot schedule. The snapshots it took stay until they expire or are deleted.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="schedule">Schedule name or identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when deleted; false when it did not exist.</returns>
        public Task<bool> DeleteSnapshotScheduleAsync(string container, string schedule, CancellationToken token = default)
        {
            return DeleteOrFalseAsync(SchedulePath(container, schedule), token);
        }

        #endregion

        #region Private-Methods-Snapshots

        private string ContainerSubPath(string container, string suffix)
        {
            return Path("/v1.0/containers/" + Escape(RequireText(container, nameof(container))) + suffix);
        }

        private string SnapshotsPath(string container)
        {
            return ContainerSubPath(container, "/snapshots");
        }

        private string SnapshotPath(string container, string snapshot)
        {
            return SnapshotsPath(container) + "/" + Escape(RequireText(snapshot, nameof(snapshot)));
        }

        private string SchedulePath(string container, string schedule)
        {
            return ContainerSubPath(container, "/snapshot-schedules/" + Escape(RequireText(schedule, nameof(schedule))));
        }

        private static string RequireText(string value, string name)
        {
            if (String.IsNullOrEmpty(value)) throw new ArgumentException(name + " is required.", name);
            return value;
        }

        private static string PagingQuery(int maxResults, int skip, string? continuationToken)
        {
            string query = "?maxResults=" + maxResults.ToString(CultureInfo.InvariantCulture);
            if (skip > 0) query += "&skip=" + skip.ToString(CultureInfo.InvariantCulture);
            if (!String.IsNullOrEmpty(continuationToken)) query += "&continuationToken=" + Escape(continuationToken);
            return query;
        }

        private static string SnapshotListQuery(SnapshotListRequest request)
        {
            string query = PagingQuery(request.MaxResults, request.Skip, request.ContinuationToken);
            if (request.Kind.HasValue) query += "&kind=" + request.Kind.Value.ToString();
            return query;
        }

        private async Task<bool> DeleteOrFalseAsync(string path, CancellationToken token)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Delete, path))
            using (HttpResponseMessage response = await SendRawAsync(message, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
            {
                if (response.StatusCode == HttpStatusCode.NotFound) return false;
                await EnsureSuccessAsync(response, token).ConfigureAwait(false);
                return true;
            }
        }

        #endregion
    }
}
