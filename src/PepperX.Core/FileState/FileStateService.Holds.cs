namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server.State;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Nfs;

    /// <summary>
    /// What clients hold, and its release by an administrator (FILE_PROTOCOLS_PLAN.md FP16.6).
    /// </summary>
    /// <remarks>
    /// A server keeps the opens of its clients, and the locks of NFSv4 clients, in its own memory as well as in the state store. So the
    /// server that serves the client does the release: at once when it runs in this process, else by an order it finds in the store.
    /// Locks of NFSv3 and SMB clients are only in the store. State of an instance whose lease ended has no server any more.
    /// </remarks>
    public sealed partial class FileStateService
    {
        #region Public-Members

        /// <summary>
        /// Orders to release what a client holds.
        /// </summary>
        public IFileHoldOrderStore Orders { get; }

        #endregion

        #region Private-Members

        private static readonly TimeSpan _OrderInterval = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan _AnswerPoll = TimeSpan.FromMilliseconds(100);
        private const string _NoServer = "The server that serves the client has not answered. It carries the order out when it does; if it is gone, what it held ends with its lease.";
        private readonly ConcurrentDictionary<string, IFileHoldReleaser> _Releasers = new ConcurrentDictionary<string, IFileHoldReleaser>(StringComparer.Ordinal);
        private Timer? _OrderTimer = null;
        private int _Ordering = 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Name the server of this process that serves an instance's clients.
        /// </summary>
        /// <param name="instanceId">Instance.</param>
        /// <param name="releaser">Server.</param>
        public void AddReleaser(string instanceId, IFileHoldReleaser releaser)
        {
            ArgumentException.ThrowIfNullOrEmpty(instanceId);
            _Releasers[instanceId] = releaser ?? throw new ArgumentNullException(nameof(releaser));
        }

        /// <summary>
        /// Forget the server of an instance.
        /// </summary>
        /// <param name="instanceId">Instance.</param>
        public void RemoveReleaser(string instanceId)
        {
            ArgumentException.ThrowIfNullOrEmpty(instanceId);
            _Releasers.TryRemove(instanceId, out _);
        }

        /// <summary>
        /// What clients hold on any controller and any server outside the cluster, oldest first.
        /// </summary>
        /// <param name="filter">Which ones.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records.</returns>
        public async Task<List<FileHoldRecord>> ListHoldsAsync(FileHoldFilter filter, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(filter);
            DateTimeOffset now = _Clock.GetUtcNow();
            List<FileHoldRecord> holds = await Nfs.ListHoldsAsync(filter, now, token).ConfigureAwait(false);
            holds.AddRange(await Smb.ListHoldsAsync(filter, now, token).ConfigureAwait(false));
            holds.Sort((a, b) =>
            {
                int since = a.SinceUtc.CompareTo(b.SinceUtc);
                return since != 0 ? since : String.CompareOrdinal(a.Id, b.Id);
            });
            return holds;
        }

        /// <summary>
        /// Take an open or the locks of an owner away from the client that holds them.
        /// </summary>
        /// <param name="hold">What to release, as listed.</param>
        /// <param name="wait">The longest wait for the server that serves the client.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The outcome, and why when it is not Released.</returns>
        public async Task<KeyValuePair<FileHoldReleaseOutcomeEnum, string?>> ReleaseHoldAsync(FileHoldRecord hold, TimeSpan wait, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(hold);
            DateTime deadline = DateTime.UtcNow.Add(wait);
            if (_Releasers.TryGetValue(hold.InstanceId, out IFileHoldReleaser? local))
            {
                // A close waits for the request that runs on the file, and that may take long.
                Task<string?> release = local.ReleaseAsync(hold, CancellationToken.None);
                if (await Task.WhenAny(release, Task.Delay(wait, token)).ConfigureAwait(false) != release)
                {
                    token.ThrowIfCancellationRequested();
                    return new KeyValuePair<FileHoldReleaseOutcomeEnum, string?>(FileHoldReleaseOutcomeEnum.Pending, "A request of the client still runs on the file. It is released after that.");
                }
                return Outcome(await release.ConfigureAwait(false));
            }
            if (!hold.IsRemote && (!hold.InstanceLive || !IsInServerMemory(hold))) return Outcome(await ReleaseInStoreAsync(hold, token).ConfigureAwait(false));
            if (hold.IsRemote && !hold.InstanceLive) return Outcome(await ReleaseInStoreAsync(hold, token).ConfigureAwait(false));

            long order = await Orders.AddAsync(hold, token).ConfigureAwait(false);
            while (true)
            {
                FileHoldOrder? state = await Orders.ReadAsync(order, token).ConfigureAwait(false);
                if (state?.Released != null) return Outcome(state.Released.Value ? null : state.Message ?? "The server that serves the client did not release it.");
                if (DateTime.UtcNow >= deadline) return new KeyValuePair<FileHoldReleaseOutcomeEnum, string?>(FileHoldReleaseOutcomeEnum.Pending, _NoServer);
                await Task.Delay(_AnswerPoll, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Release in the state store alone.
        /// </summary>
        /// <param name="hold">What to release.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Null when it is released; else why not.</returns>
        public async Task<string?> ReleaseInStoreAsync(FileHoldRecord hold, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(hold);
            if (hold.Protocol == FileStateProtocolEnum.Smb)
            {
                if (hold.Kind == FileHoldKindEnum.Lock) return await Smb.ReleaseLocksAsync(hold.SmbFile!, hold.OpenKey!, token).ConfigureAwait(false) ? null : "The file's state kept changing. Try again.";
                if (hold.InstanceLive) return "Only the server that serves the client can close an SMB open.";
                await Smb.ExpireInstancesAsync(token).ConfigureAwait(false);
                return null;
            }
            if (hold.Kind == FileHoldKindEnum.Open)
            {
                await Nfs.RemoveOpenAsync(hold.OpenKey!, token).ConfigureAwait(false);
                return null;
            }
            NfsStateLock held = hold.Lock!;
            await Nfs.ReleaseLockAsync(held.WithSpan(0UL, UInt64.MaxValue), token).ConfigureAwait(false);
            // An NFSv4 owner is recorded apart from its locks, and could reclaim them after a restart of its server.
            if (NfsStateRevoker.IsInMemory(hold)) await Nfs.RemoveLockOwnerAsync(new NfsStateLockOwner(held.ClientKey, NfsStateRevoker.OwnerOf(held.Owner.OwnerHandle), held.FileKey, held.InstanceId), token).ConfigureAwait(false);
            return null;
        }

        /// <summary>
        /// Release in the state store the locks a client took through an NFSv4 open that is taken away.
        /// </summary>
        /// <param name="open">The open.</param>
        /// <param name="locksGone">The locks (<see cref="NfsStateRevoker.RevokeOpenAsync"/>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task ReleaseLocksOfOpenAsync(FileHoldRecord open, List<KeyValuePair<string, string>> locksGone, CancellationToken token)
        {
            foreach (FileHoldRecord hold in await ListHoldsAsync(new FileHoldFilter { ClientKey = open.ClientKey }, token).ConfigureAwait(false))
            {
                if (hold.Lock == null || !NfsStateRevoker.WentWith(locksGone, hold.Lock.Owner.OwnerHandle, hold.Lock.FileKey)) continue;
                await ReleaseInStoreAsync(hold, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Log what an administrator released.
        /// </summary>
        /// <param name="item">What, and the outcome.</param>
        /// <param name="requester">Who asked.</param>
        /// <param name="reason">Why, or null.</param>
        internal void LogRelease(FileHoldReleaseItem item, string requester, string? reason)
        {
            FileHold hold = item.Hold;
            _Logging?.Warn(_Header + "release of " + hold.Protocol + " " + hold.Kind + " " + hold.Id + " asked by " + OneLine(requester) + ": " + item.Outcome
                + ", client " + OneLine(hold.ClientName ?? hold.ClientId) + " on " + hold.InstanceId + ", file " + OneLine((hold.Container ?? "?") + "/" + (hold.Path ?? "#" + hold.ObjectId))
                + (String.IsNullOrEmpty(reason) ? String.Empty : ", reason: " + OneLine(reason)) + (item.Message == null ? String.Empty : " (" + item.Message + ")"));
        }

        /// <summary>
        /// Carry out the orders for the servers of this process, once.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Orders answered.</returns>
        public async Task<int> RunOrdersAsync(CancellationToken token = default)
        {
            ICollection<string> instances = _Releasers.Keys;
            if (instances.Count == 0) return 0;
            IReadOnlyList<FileHoldOrder> orders = await Orders.ListOpenAsync(new List<string>(instances), token).ConfigureAwait(false);
            if (orders.Count == 0) return 0;
            Dictionary<string, FileHoldRecord> held = new Dictionary<string, FileHoldRecord>(StringComparer.Ordinal);
            foreach (FileHoldRecord hold in await ListHoldsAsync(new FileHoldFilter(), token).ConfigureAwait(false)) held[hold.Id] = hold;
            int answered = 0;
            foreach (FileHoldOrder order in orders)
            {
                string? failure = null;
                if (held.TryGetValue(order.HoldId, out FileHoldRecord? hold) && _Releasers.TryGetValue(order.InstanceId, out IFileHoldReleaser? releaser))
                {
                    try
                    {
                        failure = await releaser.ReleaseAsync(hold, token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
                    {
                        failure = ex.GetType().Name + ": " + ex.Message;
                    }
                }
                await Orders.AnswerAsync(order.OrderId, order.InstanceId, failure, token).ConfigureAwait(false);
                if (failure == null) _Logging?.Warn(_Header + "released by an administrator's order: " + order.Kind + " " + order.HoldId + " of instance " + order.InstanceId);
                answered++;
            }
            return answered;
        }

        #endregion

        #region Private-Methods

        private static bool IsInServerMemory(FileHoldRecord hold)
        {
            if (hold.Protocol == FileStateProtocolEnum.Smb) return hold.Kind == FileHoldKindEnum.Open;
            // The state routes keep nothing in memory.
            return !hold.InstanceId.EndsWith(Services.FileSystemApiService.ApiInstanceSuffix, StringComparison.Ordinal) && NfsStateRevoker.IsInMemory(hold);
        }

        private static KeyValuePair<FileHoldReleaseOutcomeEnum, string?> Outcome(string? failure)
        {
            return new KeyValuePair<FileHoldReleaseOutcomeEnum, string?>(failure == null ? FileHoldReleaseOutcomeEnum.Released : FileHoldReleaseOutcomeEnum.Failed, failure);
        }

        // Names come from clients, so a line break in one must not start a new log line.
        private static string OneLine(string text)
        {
            char[] line = text.ToCharArray();
            for (int i = 0; i < line.Length; i++)
            {
                if (Char.IsControl(line[i])) line[i] = '?';
            }
            return new string(line);
        }

        private void OrderTick()
        {
            if (Volatile.Read(ref _Disposed) != 0 || _Releasers.IsEmpty) return;
            if (Interlocked.Exchange(ref _Ordering, 1) != 0) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    await RunOrdersAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _Logging?.Warn(_Header + "reading the orders to release locks and opens failed: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref _Ordering, 0);
                }
            });
        }

        #endregion
    }
}
