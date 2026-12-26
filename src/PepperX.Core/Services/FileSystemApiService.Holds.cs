namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Core.Nfs;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// The opens and locks clients hold, and their release by an administrator (FILE_PROTOCOLS_PLAN.md FP16.6). A client that vanished
    /// keeps its NFSv3 locks, and behind some proxies its SMB opens, until somebody who knows that it is gone releases them.
    /// </summary>
    public sealed partial class FileSystemApiService
    {
        #region Private-Members

        private const int _MaxReasonLength = 256;
        private const int _MaxMessageLength = 1024;
        private const int _ReleasesAtOnce = 16;
        private const int _OrderPollMs = 1000;
        private const int _MaxContainersRead = 16;
        private const string _WardenNlm = "nlm:";
        // What a server waits for the server that holds the state. A server takes its orders every second.
        private static readonly TimeSpan _ReleaseWait = TimeSpan.FromSeconds(10);
        // The client ID of clients that send none (SMB 2.0.2).
        private static readonly string _NoClientGuid = Guid.Empty.ToString("N");

        #endregion

        #region Public-Methods

        /// <summary>
        /// List the opens and locks clients hold on every controller and every Warden, the oldest first.
        /// </summary>
        /// <param name="query">Query, or null for the first 100.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        public async Task<EnumerationResult<FileHold>> EnumerateHoldsAsync(FileHoldQuery? query, CancellationToken token = default)
        {
            query ??= new FileHoldQuery();
            FileStateService state = HoldState();
            HoldNames names = new HoldNames();
            List<FileHoldRecord> all = await HoldsAsync(state, query.ClientId, query.Containers, names, token).ConfigureAwait(false);
            all.RemoveAll(hold => (query.Kind != null && hold.Kind != query.Kind) || (query.Protocol != null && hold.Protocol != query.Protocol)
                || (!String.IsNullOrEmpty(query.NodeId) && !String.Equals(hold.NodeId, query.NodeId, StringComparison.Ordinal)));

            int start = query.Skip;
            if (!String.IsNullOrEmpty(query.ContinuationToken))
            {
                start = 0;
                while (start < all.Count && String.CompareOrdinal(PageKey(all[start]), query.ContinuationToken) <= 0) start++;
            }
            int end = Math.Min(all.Count, start + query.MaxResults);
            EnumerationResult<FileHold> page = new EnumerationResult<FileHold> { MaxResults = query.MaxResults };
            for (int i = start; i < end; i++) page.Objects.Add(await HoldOfAsync(all[i], names, token).ConfigureAwait(false));
            page.EndOfResults = end >= all.Count;
            page.ContinuationToken = !page.EndOfResults && end > start ? PageKey(all[end - 1]) : null;
            page.TotalRecords = all.Count;
            page.RecordsRemaining = Math.Max(0, all.Count - end);
            page.EndUtc = DateTime.UtcNow;
            return page;
        }

        /// <summary>
        /// Release one open or lock, or everything one client holds. Nothing here checks that the client is gone: a client that is
        /// still there loses what it held, and its next request on it fails.
        /// </summary>
        /// <param name="request">What to release.</param>
        /// <param name="requester">Who asks, for the log.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The outcome of each open and lock.</returns>
        /// <exception cref="ArgumentException">The request names neither or both of Id and ClientId.</exception>
        /// <exception cref="PepperXException">NotFound when nothing matches.</exception>
        public async Task<FileHoldReleaseResult> ReleaseHoldsAsync(FileHoldReleaseRequest request, string requester, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (String.IsNullOrEmpty(request.Id) == String.IsNullOrEmpty(request.ClientId)) throw new ArgumentException("Give either Id, for one open or lock, or ClientId, for everything a client holds.");
            if (request.Reason != null && request.Reason.Length > _MaxReasonLength) throw new ArgumentException("Reason must be at most " + _MaxReasonLength + " characters.");
            if (String.Equals(request.ClientId, _NoClientGuid, StringComparison.Ordinal)) throw new ArgumentException("Every SMB client that sends no client ID has this one. Release by Id.");
            FileStateService state = HoldState();
            HoldNames names = new HoldNames();
            List<FileHoldRecord> holds = await HoldsAsync(state, request.ClientId, request.Containers, names, token).ConfigureAwait(false);
            if (request.Id != null) holds.RemoveAll(hold => !String.Equals(hold.Id, request.Id, StringComparison.Ordinal));
            if (holds.Count == 0) throw new PepperXException(ApiErrorEnum.NotFound, 404, request.Id != null ? "No client holds '" + request.Id + "' any more." : "Client '" + request.ClientId + "' holds nothing.");

            // Paths are read before the release: an unlinked file has none after its last close.
            List<FileHoldReleaseItem> items = new List<FileHoldReleaseItem>();
            foreach (FileHoldRecord hold in holds) items.Add(new FileHoldReleaseItem { Hold = await HoldOfAsync(hold, names, token).ConfigureAwait(false) });

            // An open takes its locks along, so opens go first.
            DateTime deadline = DateTime.UtcNow.Add(_ReleaseWait);
            await ReleaseKindAsync(state, FileHoldKindEnum.Open, holds, items, deadline, token).ConfigureAwait(false);
            await ReleaseKindAsync(state, FileHoldKindEnum.Lock, holds, items, deadline, token).ConfigureAwait(false);

            FileHoldReleaseResult result = new FileHoldReleaseResult { Items = items };
            foreach (FileHoldReleaseItem item in items)
            {
                if (item.Outcome == FileHoldReleaseOutcomeEnum.Released) result.Released++;
                else if (item.Outcome == FileHoldReleaseOutcomeEnum.Pending) result.Pending++;
                else result.Failed++;
                FileStateTelemetry.RecordRelease(item.Hold.Protocol, item.Hold.Kind, item.Outcome);
                state.LogRelease(item, requester, request.Reason);
            }
            return result;
        }

        /// <summary>
        /// The orders to release what clients of a server outside the cluster hold. Waits for one when there is none.
        /// </summary>
        /// <param name="instanceId">Instance.</param>
        /// <param name="protocol">Its protocol.</param>
        /// <param name="stateToken">Its token.</param>
        /// <param name="waitMs">Longest wait, 0 to <see cref="MaxStateWaitMs"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The orders.</returns>
        /// <exception cref="PepperXException">PreconditionFailed when the token is not current or the lease ended.</exception>
        public async Task<FileHoldOrderList> TakeReleasesAsync(string instanceId, FileStateProtocolEnum protocol, string? stateToken, int waitMs, CancellationToken token = default)
        {
            if (waitMs < 0 || waitMs > MaxStateWaitMs) throw new ArgumentException("waitMs must be 0 to " + MaxStateWaitMs + ".");
            FileStateService state = RemoteState();
            FileStateGuard guard = GuardOf(instanceId, stateToken);
            long until = Environment.TickCount64 + waitMs;
            FileHoldOrderList list = new FileHoldOrderList();
            while (true)
            {
                await RequireLiveAsync(state, protocol, guard, token).ConfigureAwait(false);
                List<FileHoldOrder> open = new List<FileHoldOrder>(await state.Orders.ListOpenAsync(new string[] { instanceId }, token).ConfigureAwait(false));
                open.RemoveAll(order => order.Protocol != protocol);
                if (open.Count > 0)
                {
                    Dictionary<string, FileHoldRecord> held = new Dictionary<string, FileHoldRecord>(StringComparer.Ordinal);
                    foreach (FileHoldRecord hold in await state.ListHoldsAsync(new FileHoldFilter(), token).ConfigureAwait(false)) held[hold.Id] = hold;
                    HoldNames names = new HoldNames();
                    foreach (FileHoldOrder order in open)
                    {
                        // The client let go of it since.
                        if (!held.TryGetValue(order.HoldId, out FileHoldRecord? hold)) await state.Orders.AnswerAsync(order.OrderId, instanceId, null, token).ConfigureAwait(false);
                        else list.Orders.Add(await DescribeAsync(order, hold, names, token).ConfigureAwait(false));
                    }
                }
                long left = until - Environment.TickCount64;
                if (list.Orders.Count > 0 || left <= 0) return list;
                await Task.Delay((int)Math.Min(left, _OrderPollMs), token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Take the answer of a server outside the cluster to an order.
        /// </summary>
        /// <param name="instanceId">Instance.</param>
        /// <param name="protocol">Its protocol.</param>
        /// <param name="answer">Answer.</param>
        /// <param name="stateToken">Its token.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="PepperXException">PreconditionFailed when the token is not current or the lease ended.</exception>
        public async Task AnswerReleaseAsync(string instanceId, FileStateProtocolEnum protocol, FileHoldOrderAnswer answer, string? stateToken, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(answer);
            FileStateService state = RemoteState();
            await RequireLiveAsync(state, protocol, GuardOf(instanceId, stateToken), token).ConfigureAwait(false);
            string message = String.IsNullOrEmpty(answer.Message) ? "The server that serves the client did not release it." : answer.Message;
            if (message.Length > _MaxMessageLength) message = message.Substring(0, _MaxMessageLength);
            await state.Orders.AnswerAsync(answer.OrderId, instanceId, answer.Released ? null : message, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private FileStateService HoldState()
        {
            return _State ?? throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "This controller keeps no file protocol state.");
        }

        private static string PageKey(FileHoldRecord hold)
        {
            return hold.SinceUtc.UtcTicks.ToString("D19", CultureInfo.InvariantCulture) + "-" + hold.Id;
        }

        private async Task<List<FileHoldRecord>> HoldsAsync(FileStateService state, string? clientId, List<string>? containers, HoldNames names, CancellationToken token)
        {
            FileHoldFilter filter = new FileHoldFilter { ClientKey = String.IsNullOrEmpty(clientId) ? null : clientId };
            if (containers != null && containers.Count <= _MaxContainersRead)
            {
                List<string> ids = new List<string>();
                foreach (string name in containers)
                {
                    Container? container = await _Db.Containers.ReadByNameAsync(name, token).ConfigureAwait(false);
                    if (container != null) ids.Add(container.Id);
                }
                filter.ContainerIds = ids.ToArray();
                return await state.ListHoldsAsync(filter, token).ConfigureAwait(false);
            }

            List<FileHoldRecord> holds = await state.ListHoldsAsync(filter, token).ConfigureAwait(false);
            if (containers == null) return holds;
            // Warden names every container of a tenant; far fewer have files in use.
            HashSet<string> wanted = new HashSet<string>(containers, StringComparer.Ordinal);
            List<FileHoldRecord> kept = new List<FileHoldRecord>();
            foreach (FileHoldRecord hold in holds)
            {
                Container? container = await HoldContainerAsync(hold, names, token).ConfigureAwait(false);
                if (container != null && wanted.Contains(container.Name)) kept.Add(hold);
            }
            return kept;
        }

        private static async Task ReleaseKindAsync(FileStateService state, FileHoldKindEnum kind, List<FileHoldRecord> holds, List<FileHoldReleaseItem> items, DateTime deadline, CancellationToken token)
        {
            List<int> matching = new List<int>();
            for (int i = 0; i < holds.Count; i++)
            {
                if (holds[i].Kind == kind) matching.Add(i);
            }
            // After the deadline the rest is still ordered, and reported as Pending.
            await Parallel.ForEachAsync(matching, new ParallelOptions { MaxDegreeOfParallelism = _ReleasesAtOnce, CancellationToken = token }, async (i, stop) =>
            {
                TimeSpan left = deadline - DateTime.UtcNow;
                try
                {
                    KeyValuePair<FileHoldReleaseOutcomeEnum, string?> outcome = await state.ReleaseHoldAsync(holds[i], left > TimeSpan.Zero ? left : TimeSpan.Zero, stop).ConfigureAwait(false);
                    items[i].Outcome = outcome.Key;
                    items[i].Message = outcome.Value;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
                {
                    items[i].Outcome = FileHoldReleaseOutcomeEnum.Failed;
                    items[i].Message = ex.Message;
                }
            }).ConfigureAwait(false);
        }

        private async Task<FileHoldOrder> DescribeAsync(FileHoldOrder order, FileHoldRecord hold, HoldNames names, CancellationToken token)
        {
            order.ClientId = hold.ClientKey;
            order.OpenId = hold.OpenKey;
            order.ObjectId = hold.Target?.ObjectId ?? 0;
            order.Container = (await HoldContainerAsync(hold, names, token).ConfigureAwait(false))?.Name;
            if (hold.Lock != null)
                order.LockOwner = new FileNfsLockOwner { Caller = hold.Lock.Owner.CallerName, ProcessId = hold.Lock.Owner.ProcessId, Handle = Convert.ToHexString(hold.Lock.Owner.OwnerHandle.Span) };
            return order;
        }

        private async Task<Container?> HoldContainerAsync(FileHoldRecord hold, HoldNames names, CancellationToken token)
        {
            if (hold.Target == null) return null;
            if (!names.Containers.TryGetValue(hold.Target.ContainerId, out Container? container))
                names.Containers[hold.Target.ContainerId] = container = await _Db.Containers.ReadByIdAsync(hold.Target.ContainerId, token).ConfigureAwait(false);
            return container;
        }

        private async Task<FileHold> HoldOfAsync(FileHoldRecord hold, HoldNames names, CancellationToken token)
        {
            Container? container = await HoldContainerAsync(hold, names, token).ConfigureAwait(false);
            string? path = null;
            string file = hold.Target?.ContainerId + ":" + hold.Target?.ObjectId;
            if (container != null && !names.Paths.TryGetValue(file, out path))
                names.Paths[file] = path = await PathOfObjectAsync(container, hold.Target!.ObjectId, token).ConfigureAwait(false);
            DateTime since = hold.SinceUtc.UtcDateTime;
            return new FileHold
            {
                Id = hold.Id,
                Kind = hold.Kind,
                Protocol = hold.Protocol,
                ClientProtocol = hold.ClientProtocol,
                ClientId = hold.ClientKey,
                ClientName = ClientNameOf(hold),
                Container = container?.Name,
                ObjectId = hold.Target?.ObjectId,
                Path = path,
                Owner = OwnerNameOf(hold),
                Access = (FileShareModeEnum)hold.Access,
                Deny = (FileShareModeEnum)hold.Deny,
                Ranges = hold.Ranges,
                InstanceId = hold.InstanceId,
                NodeId = hold.NodeId,
                InstanceLive = hold.InstanceLive,
                SinceUtc = since,
                AgeSeconds = Math.Max(0L, (long)(DateTime.UtcNow - since).TotalSeconds),
                LastSeenUtc = hold.LastSeenUtc?.UtcDateTime,
                ExpiresUtc = hold.ExpiresUtc?.UtcDateTime,
                Detached = hold.Detached
            };
        }

        private static string? OwnerNameOf(FileHoldRecord hold)
        {
            if (hold.Lock == null) return hold.OwnerKey;
            if (NfsStateRevoker.IsInMemory(hold)) return NfsStateRevoker.OwnerOf(hold.Lock.Owner.OwnerHandle);
            return hold.Lock.Owner.ProcessId.ToString(CultureInfo.InvariantCulture);
        }

        // What the client calls itself: the host name of an NFSv3 client, the owner string of an NFSv4 client, user and address for SMB.
        private static string? ClientNameOf(FileHoldRecord hold)
        {
            if (hold.Protocol == FileStateProtocolEnum.Smb) return String.IsNullOrEmpty(hold.ClientName) ? null : hold.ClientName;
            if (hold.Lock != null && !NfsStateRevoker.IsInMemory(hold)) return String.IsNullOrEmpty(hold.Lock.Owner.CallerName) ? null : hold.Lock.Owner.CallerName;
            if (String.IsNullOrEmpty(hold.Identity)) return null;
            string identity = hold.Identity;
            if (hold.IsRemote && identity.StartsWith(RemoteIdentityPrefix, StringComparison.Ordinal)) identity = identity.Substring(identity.IndexOf(':', RemoteIdentityPrefix.Length) + 1);
            if (identity.StartsWith(_WardenNlm, StringComparison.Ordinal)) return identity.Substring(identity.LastIndexOf(':') + 1);
            string owner = identity.Substring(identity.IndexOf(':') + 1);
            if (owner.Length == 0 || owner.Length % 2 != 0) return identity;
            try
            {
                string text = new UTF8Encoding(false, true).GetString(Convert.FromHexString(owner)).TrimEnd('\0');
                foreach (char c in text)
                {
                    if (Char.IsControl(c)) return owner;
                }
                return text;
            }
            catch (Exception ex) when (ex is FormatException || ex is ArgumentException)
            {
                return identity;
            }
        }

        #endregion
    }
}
