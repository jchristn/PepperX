namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using PepperX.Core.Enums;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Oplocks and leases as <see cref="ICachingGrantHolder"/>: a recall is a break, sent through the shared state store to the SMB
    /// server the client is connected to, on any node. It works on a node that serves no SMB itself.
    /// </summary>
    public sealed class SmbCachingGrantHolder : ICachingGrantHolder
    {
        #region Public-Members

        /// <inheritdoc/>
        public FileStateProtocolEnum Protocol { get; } = FileStateProtocolEnum.Smb;

        /// <inheritdoc/>
        public bool CoversOtherNodes { get; } = true;

        /// <summary>
        /// What the clients of this node cache of an object. Null while this node serves no SMB.
        /// </summary>
        public Func<long, Smb2LeaseState>? Here { get; set; } = null;

        /// <summary>
        /// The instance of this node's SMB server. Null while this node serves no SMB.
        /// </summary>
        public Func<string>? InstanceHere { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly string _Header = "[SmbCachingGrantHolder] ";
        private const Smb2LeaseState _All = Smb2LeaseState.ReadCaching | Smb2LeaseState.WriteCaching | Smb2LeaseState.HandleCaching;
        // The client's server revokes when the time is up. Only when it says nothing by then is it done from here.
        private static readonly TimeSpan _AnswerGrace = TimeSpan.FromSeconds(1);
        private const int _MaxRounds = 8;
        private readonly IClusterCifsStateStore _Store;
        private readonly LoggingModule? _Logging;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">SMB state of the cluster.</param>
        /// <param name="logging">Logging module.</param>
        /// <exception cref="ArgumentNullException">Store is null.</exception>
        public SmbCachingGrantHolder(IClusterCifsStateStore store, LoggingModule? logging = null)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public bool HoldsHere(long objectId, CachingConflictEnum conflict)
        {
            Func<long, Smb2LeaseState>? here = Here;
            return here != null && (here(objectId) & MaskOf(conflict)) != 0;
        }

        /// <inheritdoc/>
        public async Task RecallAsync(CachingRecall recall, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(recall);
            OpenCifsSharedFileKey file = new OpenCifsSharedFileKey(recall.ContainerId, unchecked((ulong)recall.ObjectId));
            Smb2LeaseState mask = MaskOf(recall.Conflict);
            string? spared = recall.WrittenBy == Protocol ? InstanceHere?.Invoke() : null;
            long start = Stopwatch.GetTimestamp();
            int recalled = 0;
            using (CancellationTokenSource bound = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                bound.CancelAfter(recall.Timeout + _AnswerGrace);
                // A client can be granted caching again while others give theirs up, so what is left is looked at again.
                for (int round = 0; round < _MaxRounds && !bound.IsCancellationRequested; round++)
                {
                    List<OpenCifsSharedOpen> held = Conflicting(await ReadAsync(file, token).ConfigureAwait(false), mask, spared, true);
                    if (held.Count == 0)
                    {
                        if (recalled > 0) _Logging?.Debug(_Header + "recalled " + recalled + " oplock(s) and lease(s) on object " + recall.ObjectId + " in container " + recall.ContainerId + " for " + recall.Conflict + " in " + (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds + " ms");
                        return;
                    }
                    List<Task<bool>> breaks = new List<Task<bool>>(held.Count);
                    foreach (OpenCifsSharedOpen open in held) breaks.Add(BreakAsync(recall, file, open, mask, bound.Token, token));
                    recalled += held.Count;
                    bool[] answered = await Task.WhenAll(breaks).ConfigureAwait(false);
                    if (Array.IndexOf(answered, false) >= 0) break;
                }
            }
            await RevokeAsync(file, mask, spared, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private static Smb2LeaseState MaskOf(CachingConflictEnum conflict)
        {
            // A lease that caches handles is waited for only when the handles are asked for too (OpenCIFS), so a write asks for all of it.
            // Nobody waits for a folder's: a slow client that only shows a folder does not hold up writes to it.
            if (conflict == CachingConflictEnum.Read) return Smb2LeaseState.WriteCaching;
            return conflict == CachingConflictEnum.Listing ? Smb2LeaseState.ReadCaching | Smb2LeaseState.WriteCaching : _All;
        }

        private async Task<OpenCifsSharedFileState> ReadAsync(OpenCifsSharedFileKey file, CancellationToken token)
        {
            return (await _Store.ReadAsync(file, token).ConfigureAwait(false)).State;
        }

        // The opens in the way; of those that share a lease only one when a break is to be sent, since it is broken once for all.
        private static List<OpenCifsSharedOpen> Conflicting(OpenCifsSharedFileState state, Smb2LeaseState mask, string? spared, bool oncePerLease)
        {
            List<OpenCifsSharedOpen> held = new List<OpenCifsSharedOpen>();
            foreach (OpenCifsSharedOpen open in state.Opens)
            {
                if ((open.EffectiveCaching & mask) == 0 || String.Equals(open.InstanceId, spared, StringComparison.Ordinal)) continue;
                if (oncePerLease && held.Exists(other => String.Equals(other.InstanceId, open.InstanceId, StringComparison.Ordinal) && other.SharesLeaseWith(open))) continue;
                held.Add(open);
            }
            return held;
        }

        // False when nobody answers for the client.
        private async Task<bool> BreakAsync(CachingRecall recall, OpenCifsSharedFileKey file, OpenCifsSharedOpen open, Smb2LeaseState mask, CancellationToken bound, CancellationToken token)
        {
            string kind = open.LeaseKey.HasValue ? "lease" : "oplock";
            long start = Stopwatch.GetTimestamp();
            FileStateTelemetry.RecordRecall(FileOperationTelemetry.Smb, kind);
            OpenCifsSharedBreakResult result;
            try
            {
                result = await _Store.SendBreakAsync(new OpenCifsSharedBreakRequest(file, open.OpenId, open.InstanceId, mask, null), bound).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                LogRevoked(recall, open, kind, start);
                return false;
            }
            // A client that closed the file instead of acknowledging, as Linux does with one it only kept open, counts as timed out too.
            if (result.Outcome == OpenCifsSharedBreakOutcome.TimedOut && (await ReadAsync(file, token).ConfigureAwait(false)).FindOpen(open.OpenId) != null) LogRevoked(recall, open, kind, start);
            return result.Outcome != OpenCifsSharedBreakOutcome.InstanceUnavailable;
        }

        private void LogRevoked(CachingRecall recall, OpenCifsSharedOpen open, string kind, long start)
        {
            _Logging?.Warn(_Header + "Revoked " + kind + " on object " + recall.ObjectId + " after " + (long)Math.Round(Stopwatch.GetElapsedTime(start).TotalSeconds) + " s (Files.RecallTimeoutSeconds): client " + open.ClientGuid + " of " + open.InstanceId + " did not return it");
        }

        // The node of these grants is gone, or did not answer in time: they are taken out of the state, where every node looks.
        private async Task RevokeAsync(OpenCifsSharedFileKey file, Smb2LeaseState mask, string? spared, CancellationToken token)
        {
            while (true)
            {
                OpenCifsSharedFileState state = await ReadAsync(file, token).ConfigureAwait(false);
                List<OpenCifsSharedOpen> held = Conflicting(state, mask, spared, false);
                if (held.Count == 0) return;
                OpenCifsSharedFileState next = state;
                foreach (OpenCifsSharedOpen open in held) next = next.WithOpen(open.WithCaching(Smb2OplockLevel.None, Smb2LeaseState.None, false));
                if (await _Store.TryReplaceFileStateAsync(state, next, token).ConfigureAwait(false)) return;
            }
        }

        #endregion
    }
}
