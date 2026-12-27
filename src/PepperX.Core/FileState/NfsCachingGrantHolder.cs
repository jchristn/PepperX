namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server.State;
    using PepperX.Core.Enums;
    using PepperX.Core.Services;
    using SyslogLogging;

    /// <summary>
    /// NFSv4 delegations as <see cref="ICachingGrantHolder"/>. Clients get read delegations only, so an access that changes nothing
    /// conflicts with none. A recall is recorded with the delegation in the state store, and the NFS server that gave it out, on any
    /// node, sends CB_RECALL; the delegation leaves the store when the client returns it, or when the timeout has passed. It works on a
    /// node that serves no NFS itself.
    /// </summary>
    public sealed class NfsCachingGrantHolder : ICachingGrantHolder
    {
        #region Public-Members

        /// <inheritdoc/>
        public FileStateProtocolEnum Protocol { get; } = FileStateProtocolEnum.Nfs;

        /// <inheritdoc/>
        public bool CoversOtherNodes { get; } = false;

        /// <summary>
        /// The instance of this node's NFS server. Null while this node serves no NFS.
        /// </summary>
        public string? InstanceHere { get; set; } = null;

        /// <summary>
        /// Has this node's NFS server send the recalls that the store holds for it. Null while this node serves no NFS, or no NFSv4.
        /// </summary>
        public Func<CancellationToken, Task>? SendHere { get; set; } = null;

        #endregion

        #region Internal-Members

        // How the instance of the filesystem API's own state ends. Its clients cannot be told of a recall, and take grants as advisory
        // locks: they refuse other opens, and do not hold up writes.
        internal const string NotRecalledSuffix = FileSystemApiService.ApiInstanceSuffix;

        // Which containers can have delegations; null until the service has its index.
        internal ICachingGrantIndex? Index { get; set; } = null;

        // A delegation whose recall is older than this no longer counts: whoever asked for it back has gone on, or gave up waiting.
        internal TimeSpan RevokeAfter
        {
            get
            {
                return _Timeout() + _AnswerGrace;
            }
        }

        #endregion

        #region Private-Members

        private readonly string _Header = "[NfsCachingGrantHolder] ";
        private static readonly TimeSpan _AnswerGrace = TimeSpan.FromSeconds(1);
        private const int _FirstLookMs = 5;
        private const int _LookMs = 100;
        private readonly IClusterNfsStateStore _Store;
        private readonly Func<TimeSpan> _Timeout;
        private readonly LoggingModule? _Logging;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">NFS state of the cluster.</param>
        /// <param name="timeout">How long clients have to return a delegation, read for each recall.</param>
        /// <param name="logging">Logging module.</param>
        /// <exception cref="ArgumentNullException">Store or timeout is null.</exception>
        public NfsCachingGrantHolder(IClusterNfsStateStore store, Func<TimeSpan> timeout, LoggingModule? logging = null)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            _Timeout = timeout ?? throw new ArgumentNullException(nameof(timeout));
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public bool HoldsHere(long objectId, CachingConflictEnum conflict)
        {
            return conflict == CachingConflictEnum.Write && _Store.HasDelegationHere(objectId);
        }

        /// <inheritdoc/>
        public Task RecallAsync(CachingRecall recall, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(recall);
            if (recall.Conflict != CachingConflictEnum.Write) return Task.CompletedTask;
            // The commit of buffered data holds the file's buffer, which a client of this node that returns a delegation asks for the
            // file's size. Its delegations were recalled when the data came in.
            string? spared = recall.IsBuffered || recall.WrittenBy == Protocol ? InstanceHere : null;
            // The handle of an object that is gone is stale, and with it a client cannot return its delegation. The client forgets it; its
            // server does when the client's lease ends.
            return RecallAsync(recall.ContainerId, recall.ObjectId, spared, null, recall.IsGone ? null : recall.Timeout, token);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Whether the clients of an instance are asked to return their delegations.
        /// </summary>
        /// <param name="instanceId">Instance.</param>
        /// <returns>False for the filesystem API.</returns>
        internal static bool IsRecalled(string instanceId)
        {
            return !instanceId.EndsWith(NotRecalledSuffix, StringComparison.Ordinal);
        }

        /// <summary>
        /// Whether files of a container can be delegated. Answers from memory.
        /// </summary>
        /// <param name="target">A file of the container; null for a key that names no object.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if so.</returns>
        internal async ValueTask<bool> MayHoldAsync(FileStateObjectReference? target, CancellationToken token)
        {
            return target != null && Index != null && await Index.MayHoldAsync(target.ContainerId, FileStateProtocolEnum.Smb, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Take back the delegations that an open or lock of another client is in the way of. The caller holds no lock of the file.
        /// </summary>
        /// <param name="target">File.</param>
        /// <param name="client">The client that asks, whose own delegations do not count; null for none.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal Task RecallForStateAsync(FileStateObjectReference target, string? client, CancellationToken token)
        {
            return RecallAsync(target.ContainerId, target.ObjectId, null, client, _Timeout(), token);
        }

        /// <summary>
        /// Take back every delegation in a container whose exports changed, so that clients ask again what they may read. Never throws.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task RecallContainerAsync(string containerId, CancellationToken token)
        {
            try
            {
                List<Task> recalls = new List<Task>();
                HashSet<long> objects = new HashSet<long>();
                foreach (NfsStateDelegation held in await _Store.ListDelegationsAsync(containerId, null, Int32.MaxValue, token).ConfigureAwait(false))
                {
                    FileStateObjectReference? target = _Store.FileKeyResolver?.Invoke(held.FileKey);
                    if (target != null && objects.Add(target.ObjectId)) recalls.Add(RecallForStateAsync(target, null, token));
                }
                await Task.WhenAll(recalls).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _Logging?.Warn(_Header + "could not recall the delegations in container " + containerId + ": " + ex.Message);
            }
        }

        /// <summary>
        /// Another node, or an open refused on this one, asked for delegations of an instance.
        /// </summary>
        /// <param name="instanceId">Instance.</param>
        internal void Requested(string instanceId)
        {
            if (String.Equals(instanceId, InstanceHere, StringComparison.Ordinal)) Send();
        }

        #endregion

        #region Private-Methods

        // Without a timeout the clients are asked, and not waited for.
        private async Task RecallAsync(string containerId, long objectId, string? spared, string? client, TimeSpan? timeout, CancellationToken token)
        {
            long start = Stopwatch.GetTimestamp();
            int recalled = 0;
            int wait = _FirstLookMs;
            while (true)
            {
                IReadOnlyList<NfsStateDelegation> held = await _Store.RecallDelegationsAsync(containerId, objectId, spared, client, token).ConfigureAwait(false);
                if (held.Count == 0)
                {
                    if (recalled > 0) _Logging?.Debug(_Header + "recalled " + recalled + " delegation(s) on object " + objectId + " in container " + containerId + " in " + (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds + " ms");
                    return;
                }
                if (recalled == 0)
                {
                    foreach (NfsStateDelegation delegation in held)
                    {
                        if (!String.Equals(delegation.InstanceId, InstanceHere, StringComparison.Ordinal)) continue;
                        Send();
                        break;
                    }
                }
                if (timeout == null) return;
                recalled = Math.Max(recalled, held.Count);
                if (Stopwatch.GetElapsedTime(start) >= timeout)
                {
                    foreach (NfsStateDelegation delegation in held)
                    {
                        // The client's own server goes on asking, and tells it when it has revoked the delegation too.
                        await _Store.RemoveDelegationAsync(delegation.DelegationKey, token).ConfigureAwait(false);
                        _Logging?.Warn(_Header + "Revoked delegation on object " + objectId + " after " + (long)Math.Round(Stopwatch.GetElapsedTime(start).TotalSeconds) + " s (Files.RecallTimeoutSeconds): client " + delegation.ClientKey + " did not return it");
                    }
                    return;
                }
                await Task.Delay(wait, token).ConfigureAwait(false);
                wait = Math.Min(wait * 2, _LookMs);
            }
        }

        // In the background and outside the caller's context: the server calls its clients, not the client that asked.
        private void Send()
        {
            Func<CancellationToken, Task>? send = SendHere;
            if (send == null) return;
            using (ExecutionContext.SuppressFlow())
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await send(CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        // The server also reads the store at an interval.
                        _Logging?.Warn(_Header + "could not send recalls at once: " + ex.Message);
                    }
                });
            }
        }

        #endregion
    }
}
