namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage.Distributed;

    /// <summary>
    /// Mixed-version safety for content forms (archive/FILE_PROTOCOLS_PLAN.md FP1.7). Inline and multi-piece content is written only
    /// once the cluster feature <see cref="Constants.FeatureContentForms"/> is on; it is turned on, for good, the first time
    /// every live controller reports <see cref="Constants.CapabilityContentForms"/> in its heartbeat and every storage node
    /// that is not retired reports a version no older than this one. Until then a write that needs it is refused with 409
    /// <c>ClusterUpgradeRequired</c> naming the older node. The answer is cached for <c>Files.FeatureCheckIntervalSeconds</c>.
    /// Thread safe.
    /// </summary>
    public sealed class ClusterFeatureService
    {
        #region Private-Members

        private readonly IMetadataDatabaseDriver _Db;
        private readonly PepperXSettings _Settings;
        private readonly string? _NodeId;
        private readonly Func<StorageTopology?>? _Topology;
        private readonly object _Lock = new object();
        private bool _Enabled;
        private string? _Refusal;
        private DateTime _CheckedUntilUtc = DateTime.MinValue;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Database.</param>
        /// <param name="settings">Settings.</param>
        /// <param name="nodeId">This controller's node ID, or null.</param>
        /// <param name="topology">The storage cluster topology now, or null when extents are not on storage nodes.</param>
        public ClusterFeatureService(IMetadataDatabaseDriver db, PepperXSettings settings, string? nodeId, Func<StorageTopology?>? topology)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _NodeId = nodeId;
            _Topology = topology;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Refuse unless content forms are on; turns them on when every node understands them.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="PepperXException">409 <c>ClusterUpgradeRequired</c>.</exception>
        public async Task RequireContentFormsAsync(CancellationToken token)
        {
            DateTime now = DateTime.UtcNow;
            lock (_Lock)
            {
                if (_Enabled) return;
                if (now < _CheckedUntilUtc && _Refusal != null) throw Refuse(_Refusal);
            }

            string? refusal = null;
            if (!await _Db.Nodes.IsFeatureEnabledAsync(Constants.FeatureContentForms, token).ConfigureAwait(false))
            {
                refusal = await OlderNodeAsync(now, token).ConfigureAwait(false);
                if (refusal == null) await _Db.Nodes.EnableFeatureAsync(Constants.FeatureContentForms, token).ConfigureAwait(false);
            }

            lock (_Lock)
            {
                _Refusal = refusal;
                _Enabled = refusal == null;
                _CheckedUntilUtc = now.AddSeconds(_Settings.Files.FeatureCheckIntervalSeconds);
            }
            if (refusal != null) throw Refuse(refusal);
        }

        /// <summary>
        /// Forget a cached refusal, so the next write checks again.
        /// </summary>
        public void Recheck()
        {
            lock (_Lock)
            {
                _CheckedUntilUtc = DateTime.MinValue;
            }
        }

        #endregion

        #region Private-Methods

        private async Task<string?> OlderNodeAsync(DateTime now, CancellationToken token)
        {
            TimeSpan alive = TimeSpan.FromSeconds(Math.Max(1, _Settings.Cluster.NodeDeadAfterSeconds));
            foreach (NodeRecord node in await _Db.Nodes.ListAsync(token).ConfigureAwait(false))
            {
                if (String.Equals(node.Id, _NodeId, StringComparison.Ordinal)) continue;
                if (now - DateTime.SpecifyKind(node.LastHeartbeatUtc, DateTimeKind.Utc) > alive) continue;
                if (!node.Capabilities.Contains(Constants.CapabilityContentForms))
                    return "Node '" + node.Id + "' runs PepperX " + node.Version + ", which cannot read inline or multi-piece content; upgrade every node to " + Constants.ProductVersion + " or later first.";
            }

            StorageTopology? topology = _Topology?.Invoke();
            if (topology != null)
            {
                Version? ours = ParseVersion(Constants.ProductVersion);
                foreach (TopologyNode node in topology.StorageNodes.Values)
                {
                    StorageNodeRecord record = node.Row.Record;
                    if (record.State == StorageNodeStateEnum.Retired) continue;
                    Version? theirs = ParseVersion(record.Version);
                    if (ours != null && theirs != null && theirs < ours)
                        return "Storage node '" + record.Id + "' runs PepperX " + record.Version + ", older than " + Constants.ProductVersion + "; upgrade every storage node before writing inline or multi-piece content.";
                }
            }
            return null;
        }

        private static PepperXException Refuse(string message)
        {
            return new PepperXException(ApiErrorEnum.ClusterUpgradeRequired, 409, message);
        }

        private static Version? ParseVersion(string? text)
        {
            if (String.IsNullOrWhiteSpace(text)) return null;
            string core = text.Split('-', '+')[0].Trim();
            return Version.TryParse(core, out Version? parsed) ? parsed : null;
        }

        #endregion
    }
}
