namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Diagnostics;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Storage.Distributed;

    /// <summary>
    /// Protection policies, and which container follows which.
    /// </summary>
    public sealed class ProtectionPolicyService
    {
        /// <summary>
        /// Why the protection of a container cannot be replaced by nothing.
        /// </summary>
        public const string ContainerBodyRequired = "A body is required, because it replaces the protection that the container has. Send PolicyId, or {\"PolicyId\":null} for the default policy.";

        #region Private-Members

        // Counting reads every extent, so on a large cluster it is done no more often than it takes 20 times over.
        private const int _CountCostFactor = 20;
        private static readonly TimeSpan _CountLifetime = TimeSpan.FromSeconds(5);
        private readonly IMetadataDatabaseDriver _Db;
        private readonly StorageTopologyService _Topology;
        private readonly ContainerService _Containers;
        private readonly SemaphoreSlim _Counting = new SemaphoreSlim(1, 1);
        private Dictionary<string, ProtectionCount> _Counts = new Dictionary<string, ProtectionCount>(StringComparer.Ordinal);
        private DateTime _CountsExpireUtc = DateTime.MinValue;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Database.</param>
        /// <param name="topology">Topology.</param>
        /// <param name="containers">Containers. It checks the policy of a new container here.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public ProtectionPolicyService(IMetadataDatabaseDriver db, StorageTopologyService topology, ContainerService containers)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Topology = topology ?? throw new ArgumentNullException(nameof(topology));
            _Containers = containers ?? throw new ArgumentNullException(nameof(containers));
            containers.CheckProtection = CheckNewContainerAsync;
            containers.ProtectionChanged = token => _Topology.RequireCluster().ChangedAsync(token);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Failure domains that a policy needs: one for each shard.
        /// </summary>
        /// <param name="policy">Policy.</param>
        /// <returns>Domains.</returns>
        public static int DomainsOf(ProtectionPolicy policy)
        {
            ArgumentNullException.ThrowIfNull(policy);
            return policy.Scheme == ProtectionSchemeEnum.ErasureCoding ? (policy.DataShards ?? 0) + (policy.ParityShards ?? 0) : policy.Copies ?? 1;
        }

        /// <summary>
        /// Stored bytes for each byte of data.
        /// </summary>
        /// <param name="policy">Policy.</param>
        /// <returns>Overhead.</returns>
        public static double OverheadOf(ProtectionPolicy policy)
        {
            ArgumentNullException.ThrowIfNull(policy);
            return policy.Scheme == ProtectionSchemeEnum.ErasureCoding && policy.DataShards > 0 ? Math.Round((double)DomainsOf(policy) / policy.DataShards.Value, 2) : policy.Copies ?? 1;
        }

        /// <summary>
        /// List policies.
        /// </summary>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        /// <exception cref="ArgumentException">A filter or order does not apply.</exception>
        public async Task<EnumerationResult<ProtectionPolicy>> EnumerateAsync(ProtectionPolicyQuery query, CancellationToken token = default)
        {
            StorageListPage.Check(query, "protection policies", true);
            StorageTopology topology = await _Topology.ReadAsync(token).ConfigureAwait(false);
            IEnumerable<ProtectionPolicy> policies = topology.Policies.Values.Where(policy => (!query.Scheme.HasValue || policy.Scheme == query.Scheme) && (!query.IsDefault.HasValue || policy.IsDefault == query.IsDefault));
            EnumerationResult<ProtectionPolicy> page = StorageListPage.Of(policies, query, policy => policy.Id, policy => policy.Name, policy => policy.CreatedUtc);
            await DescribeAsync(page.Objects, topology, token).ConfigureAwait(false);
            return page;
        }

        /// <summary>
        /// Read a policy.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Policy.</returns>
        /// <exception cref="ProtectionPolicyNotFoundException">There is no such policy.</exception>
        public async Task<ProtectionPolicy> ReadAsync(string id, CancellationToken token = default)
        {
            StorageTopology topology = await _Topology.ReadAsync(token).ConfigureAwait(false);
            ProtectionPolicy policy = Find(topology, id);
            await DescribeAsync(new List<ProtectionPolicy> { policy }, topology, token).ConfigureAwait(false);
            return policy;
        }

        /// <summary>
        /// Create a policy.
        /// </summary>
        /// <param name="request">Policy.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Policy.</returns>
        /// <exception cref="ArgumentException">A field is missing, out of range, or of the other scheme.</exception>
        /// <exception cref="PolicyUnsatisfiableException">There are fewer failure domains than shards.</exception>
        /// <exception cref="ProtectionPolicyInUseException">The name is taken.</exception>
        public async Task<ProtectionPolicy> CreateAsync(ProtectionPolicyRequest request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            StorageCluster cluster = _Topology.RequireCluster();
            if (request.Reprotect == true) throw new ArgumentException("Reprotect applies only when updating a policy; remove it.");
            if (request.Name == null) throw new ArgumentException("Name is required.");
            ProtectionPolicy policy = new ProtectionPolicy { Id = IdGenerator.GenerateProtectionPolicyId(), Scheme = request.Scheme ?? ProtectionSchemeEnum.Replication, MinWriteShards = 0 };
            Apply(policy, request);
            StorageTopology topology = await _Topology.ReadAsync(token).ConfigureAwait(false);
            // A policy that needs RAM as well can only be given to containers marked Volatile. That is checked when one gets it.
            RequireFits(topology, policy, !policy.IsDefault);
            if (!await _Db.StorageCluster!.CreatePolicyAsync(policy, token).ConfigureAwait(false)) throw NameTaken(policy.Name);
            _Topology.Audit("protection policy " + policy.Id + " (" + policy.Name + ") was created");
            await cluster.ChangedAsync(token).ConfigureAwait(false);
            return await ReadAsync(policy.Id, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Change the fields of a policy that the request gives. New writes follow it at once.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="request">Fields.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Policy.</returns>
        /// <exception cref="ProtectionPolicyNotFoundException">There is no such policy.</exception>
        /// <exception cref="ArgumentException">A field is out of range or of the other scheme.</exception>
        /// <exception cref="PolicyUnsatisfiableException">There are fewer failure domains than shards.</exception>
        /// <exception cref="ProtectionPolicyInUseException">The name is taken.</exception>
        public async Task<ProtectionPolicy> UpdateAsync(string id, ProtectionPolicyRequest request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            StorageCluster cluster = _Topology.RequireCluster();
            StorageTopology topology = await _Topology.ReadAsync(token).ConfigureAwait(false);
            ProtectionPolicy before = Find(topology, id);
            if (request.IsDefault == false && before.IsDefault) throw new ArgumentException("IsDefault cannot be set to false on the default policy; set it to true on another policy.");
            ProtectionPolicy policy = new ProtectionPolicy
            {
                Id = before.Id,
                Name = before.Name,
                Scheme = before.Scheme,
                Copies = before.Copies,
                DataShards = before.DataShards,
                ParityShards = before.ParityShards,
                MinWriteShards = before.MinWriteShards,
                FailureDomainLevel = before.FailureDomainLevel,
                ChunkBytes = before.ChunkBytes,
                SmallObjectReplicationBelowBytes = before.SmallObjectReplicationBelowBytes,
                IsDefault = before.IsDefault
            };
            Apply(policy, request);
            bool isReshaped = policy.Scheme != before.Scheme || DomainsOf(policy) != DomainsOf(before) || policy.DataShards != before.DataShards || policy.FailureDomainLevel != before.FailureDomainLevel;
            bool isChanged = isReshaped || policy.MinWriteShards != before.MinWriteShards || policy.ChunkBytes != before.ChunkBytes || policy.SmallObjectReplicationBelowBytes != before.SmallObjectReplicationBelowBytes || policy.IsDefault != before.IsDefault;
            if (isReshaped || (policy.IsDefault && !before.IsDefault)) RequireFits(topology, policy, !policy.IsDefault && !topology.HasLastingContainers(policy.Id));
            if (isChanged || policy.Name != before.Name)
            {
                if (!await _Db.StorageCluster!.UpdatePolicyAsync(policy, token).ConfigureAwait(false)) throw NameTaken(policy.Name);
                _Topology.Audit("protection policy " + policy.Id + " (" + policy.Name + ") was changed");
                await cluster.ChangedAsync(token).ConfigureAwait(false);
            }
            if (request.Reprotect == true) await ReprotectAsync(new StorageJobRow { Job = new StorageJob { PolicyId = id } }, isChanged, token).ConfigureAwait(false);
            _CountsExpireUtc = DateTime.MinValue;
            return await ReadAsync(id, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Delete a policy that nothing uses.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ProtectionPolicyNotFoundException">There is no such policy.</exception>
        /// <exception cref="ProtectionPolicyInUseException">It is the default policy, or something uses it.</exception>
        public async Task DeleteAsync(string id, CancellationToken token = default)
        {
            StorageCluster cluster = _Topology.RequireCluster();
            StorageTopology topology = await _Topology.ReadAsync(token).ConfigureAwait(false);
            ProtectionPolicy policy = Find(topology, id);
            if (policy.IsDefault) throw new ProtectionPolicyInUseException("Policy '" + policy.Name + "' is the default. Make another policy the default first.");
            _CountsExpireUtc = DateTime.MinValue;
            await DescribeAsync(new List<ProtectionPolicy> { policy }, topology, token).ConfigureAwait(false);
            if (policy.ContainerCount > 0 || policy.ExtentCount > 0 || !await _Db.StorageCluster!.DeletePolicyAsync(id, token).ConfigureAwait(false))
                throw new ProtectionPolicyInUseException("Policy '" + policy.Name + "' is used by " + policy.ContainerCount + " container(s) and " + policy.ExtentCount + " extent(s). Assign them another policy with Reprotect true, then delete it.");
            _Topology.Audit("protection policy " + policy.Id + " (" + policy.Name + ") was deleted");
            await cluster.ChangedAsync(token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read how the data of a container is protected.
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Protection.</returns>
        /// <exception cref="ContainerNotFoundException">There is no such container.</exception>
        public async Task<ContainerProtection> ReadContainerAsync(string containerName, CancellationToken token = default)
        {
            Container container = await _Db.Containers.ReadByNameAsync(containerName, token).ConfigureAwait(false) ?? throw new ContainerNotFoundException(containerName);
            StorageTopology topology = await _Topology.ReadAsync(token).ConfigureAwait(false);
            ProtectionPolicy policy = topology.PolicyOf(container.Id);
            ContainerProtection protection = new ContainerProtection { PolicyId = policy.Id, PolicyName = policy.Name, IsInherited = container.ProtectionPolicyId == null, Volatile = container.Volatile };
            if (_Db.StorageJobs == null || _Db.StorageAudit == null)
            {
                protection.ExtentCount = container.ObjectCount;
                protection.ExtentBytes = container.TotalBytes;
                return protection;
            }
            protection.ReprotectJobId = (await _Db.StorageJobs.ListOpenAsync(token).ConfigureAwait(false)).Find(row => row.Job.Kind == StorageJobKindEnum.Reprotect && row.ContainerId == container.Id)?.Job.Id;
            ProtectionCount count = await _Db.StorageAudit.CountProtectionAsync(container.Id, token).ConfigureAwait(false);
            protection.ExtentCount = count.Extents;
            protection.ExtentBytes = count.Bytes;
            protection.OutdatedExtentCount = count.Outdated;
            return protection;
        }

        /// <summary>
        /// Set the policy of a container.
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="request">What replaces the protection it has.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Protection.</returns>
        /// <exception cref="ContainerNotFoundException">There is no such container.</exception>
        /// <exception cref="ProtectionPolicyNotFoundException">There is no such policy.</exception>
        /// <exception cref="PolicyUnsatisfiableException">The storage nodes cannot hold the policy, or could hold it only in RAM.</exception>
        public async Task<ContainerProtection> SetContainerAsync(string containerName, ContainerProtectionRequest request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            StorageCluster cluster = _Topology.RequireCluster();
            Container container = await _Db.Containers.ReadByNameAsync(containerName, token).ConfigureAwait(false) ?? throw new ContainerNotFoundException(containerName);
            StorageTopology topology = await _Topology.ReadAsync(token).ConfigureAwait(false);
            string? policyId = String.IsNullOrEmpty(request.PolicyId) ? null : request.PolicyId;
            ProtectionPolicy policy = policyId == null ? topology.DefaultPolicy : Find(topology, policyId);
            bool isChanged = policyId != container.ProtectionPolicyId || request.Volatile != container.Volatile;
            // What is in RAM must not stay there once the container is no longer marked for it.
            bool leavesRam = container.Volatile && !request.Volatile && topology.Volumes.Values.Any(volume => volume.IsInRam && volume.Record.ShardCount > 0);
            if (policyId != null || leavesRam) RequireFits(topology, policy, request.Volatile);
            if (isChanged) await _Containers.SetProtectionAsync(container, policyId, request.Volatile, token).ConfigureAwait(false);
            if (isChanged) _Topology.Audit("container " + container.Name + " follows " + (policyId == null ? "the default protection policy" : "protection policy " + policyId) + (request.Volatile ? " and may be in RAM only" : String.Empty));
            if (request.Reprotect || leavesRam)
                await ReprotectAsync(new StorageJobRow { Job = new StorageJob { ContainerName = container.Name }, ContainerId = container.Id }, isChanged, token).ConfigureAwait(false);
            _CountsExpireUtc = DateTime.MinValue;
            return await ReadContainerAsync(containerName, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        internal static string NameOf(FailureDomainLevelEnum level, int count)
        {
            return level.ToString().ToLowerInvariant() + (count == 1 ? String.Empty : "s");
        }

        private static ProtectionPolicy Find(StorageTopology topology, string id)
        {
            return topology.Policies.GetValueOrDefault(id) ?? throw new ProtectionPolicyNotFoundException(id);
        }

        private static ProtectionPolicyInUseException NameTaken(string name)
        {
            return new ProtectionPolicyInUseException("A policy named '" + name + "' already exists.");
        }

        private static void Apply(ProtectionPolicy policy, ProtectionPolicyRequest request)
        {
            if (request.Name != null)
            {
                policy.Name = request.Name.Trim();
                if (policy.Name.Length < 1 || policy.Name.Length > 64) throw new ArgumentException("Name: must have 1 to 64 characters.");
            }
            policy.Scheme = request.Scheme ?? policy.Scheme;
            if (policy.Scheme == ProtectionSchemeEnum.Replication)
            {
                RefuseField(request.DataShards.HasValue, nameof(request.DataShards), ProtectionSchemeEnum.ErasureCoding);
                RefuseField(request.ParityShards.HasValue, nameof(request.ParityShards), ProtectionSchemeEnum.ErasureCoding);
                RefuseField(request.SmallObjectReplicationBelowBytes.HasValue, nameof(request.SmallObjectReplicationBelowBytes), ProtectionSchemeEnum.ErasureCoding);
                policy.Copies = InRange(nameof(request.Copies), request.Copies ?? policy.Copies ?? 3, 1, 8);
                policy.DataShards = null;
                policy.ParityShards = null;
                policy.SmallObjectReplicationBelowBytes = null;
            }
            else
            {
                RefuseField(request.Copies.HasValue, nameof(request.Copies), ProtectionSchemeEnum.Replication);
                int? data = request.DataShards ?? policy.DataShards;
                int? parity = request.ParityShards ?? policy.ParityShards;
                if (!data.HasValue || !parity.HasValue) throw new ArgumentException("DataShards and ParityShards are required for an ErasureCoding policy.");
                policy.DataShards = InRange(nameof(request.DataShards), data.Value, 2, 16);
                policy.ParityShards = InRange(nameof(request.ParityShards), parity.Value, 1, 4);
                policy.SmallObjectReplicationBelowBytes = InRange(nameof(request.SmallObjectReplicationBelowBytes), request.SmallObjectReplicationBelowBytes ?? policy.SmallObjectReplicationBelowBytes ?? 1048576, 0, 1073741824);
                policy.Copies = null;
            }
            bool isCoded = policy.Scheme == ProtectionSchemeEnum.ErasureCoding;
            int most = DomainsOf(policy);
            int least = isCoded ? policy.DataShards!.Value + 1 : most == 1 ? 1 : 2;
            if (request.MinWriteShards.HasValue) policy.MinWriteShards = InRange(nameof(request.MinWriteShards), request.MinWriteShards.Value, least, most);
            else if (policy.MinWriteShards < least || policy.MinWriteShards > most) policy.MinWriteShards = isCoded ? least : most / 2 + 1;
            policy.FailureDomainLevel = request.FailureDomainLevel ?? policy.FailureDomainLevel;
            policy.ChunkBytes = InRange(nameof(request.ChunkBytes), request.ChunkBytes ?? policy.ChunkBytes, 65536, 16777216);
            policy.IsDefault = request.IsDefault ?? policy.IsDefault;
        }

        private static void RefuseField(bool isSet, string field, ProtectionSchemeEnum scheme)
        {
            if (isSet) throw new ArgumentException(field + " applies only to " + scheme + " policies; remove it.");
        }

        private static int InRange(string field, int value, int min, int max)
        {
            return (int)InRange(field, (long)value, min, max);
        }

        private static long InRange(string field, long value, long min, long max)
        {
            if (value < min || value > max) throw new ArgumentException(field + ": " + value + " is out of range; use " + (min == max ? min.ToString(CultureInfo.InvariantCulture) : min + " to " + max) + ".");
            return value;
        }

        private static void RequireFits(StorageTopology topology, ProtectionPolicy policy, bool isVolatile)
        {
            int required = DomainsOf(policy);
            int all = topology.CountDomains(policy.FailureDomainLevel);
            int usable = isVolatile ? all : topology.CountDomains(policy.FailureDomainLevel, null, true);
            if (usable >= required) return;
            Dictionary<string, object> context = PolicyUnsatisfiableException.ContextOf(policy.Name, policy.FailureDomainLevel, required, usable);
            if (all >= required)
            {
                throw new PolicyUnsatisfiableException("Policy '" + policy.Name + "' needs " + required + " " + NameOf(policy.FailureDomainLevel, required) + ", but only " + usable + (usable == 1 ? " has" : " have") + " a storage node that keeps its shards on disks. The others keep them in RAM, where a restart loses them. "
                    + "Add storage nodes with the Disk backend, or use the policy only for containers with Volatile set to true, if losing their data is acceptable.", context);
            }
            string level = NameOf(policy.FailureDomainLevel, 1);
            int missing = required - usable;
            throw new PolicyUnsatisfiableException("Policy '" + policy.Name + "' needs " + required + " " + NameOf(policy.FailureDomainLevel, required) + ", but only " + usable + (usable == 1 ? " is" : " are") + " healthy and active. Add " + missing + " storage node" + (missing == 1 ? String.Empty : "s") + (policy.FailureDomainLevel == FailureDomainLevelEnum.Host ? " on " : " in ") + (missing == 1 ? "another " + level : "other " + NameOf(policy.FailureDomainLevel, missing))
                + (usable > 0 ? ", or choose a policy that needs at most " + usable + "." : "."), context);
        }

        private async Task CheckNewContainerAsync(Container container, CancellationToken token)
        {
            StorageTopology topology = await _Topology.ReadAsync(token).ConfigureAwait(false);
            _Topology.RequireCluster();
            RequireFits(topology, container.ProtectionPolicyId == null ? topology.DefaultPolicy : Find(topology, container.ProtectionPolicyId), container.Volatile);
        }

        private async Task ReprotectAsync(StorageJobRow row, bool isNewGoal, CancellationToken token)
        {
            row.Job.Kind = StorageJobKindEnum.Reprotect;
            row.Job.Reason = StorageJobReasonEnum.OperatorRequest;
            row.Job.Priority = 100;
            if (isNewGoal)
            {
                // A job that runs may have rewritten extents for what the policy said before.
                foreach (StorageJobRow open in await _Db.StorageJobs!.ListOpenAsync(token).ConfigureAwait(false))
                {
                    if (open.Job.Kind == StorageJobKindEnum.Reprotect && open.ContainerId == row.ContainerId && open.Job.PolicyId == row.Job.PolicyId)
                        await _Db.StorageJobs.FinishAsync(open.Job.Id, StorageJobStateEnum.Cancelled, "Replaced, because the protection changed again.", token).ConfigureAwait(false);
                }
            }
            await _Db.StorageJobs!.CreateAsync(row, token).ConfigureAwait(false);
        }

        private async Task DescribeAsync(List<ProtectionPolicy> policies, StorageTopology topology, CancellationToken token)
        {
            foreach (ProtectionPolicy policy in policies)
            {
                policy.StorageOverhead = OverheadOf(policy);
                policy.ContainerCount = topology.ContainersOf(policy.Id);
                policy.IsSatisfiable = _Db.StorageAudit == null || topology.CountDomains(policy.FailureDomainLevel, null, !topology.IsAllInRam) >= DomainsOf(policy);
            }
            if (_Db.StorageAudit == null || _Db.StorageJobs == null) return;
            Dictionary<string, ProtectionCount> counts = await CountAsync(token).ConfigureAwait(false);
            List<StorageJobRow> open = await _Db.StorageJobs.ListOpenAsync(token).ConfigureAwait(false);
            foreach (ProtectionPolicy policy in policies)
            {
                ProtectionCount count = counts.GetValueOrDefault(policy.Id) ?? new ProtectionCount();
                policy.ExtentCount = count.Extents;
                policy.ExtentBytes = count.Bytes;
                policy.OutdatedExtentCount = count.Outdated;
                policy.ReprotectJobId = open.Find(row => row.Job.Kind == StorageJobKindEnum.Reprotect && row.Job.PolicyId == policy.Id)?.Job.Id;
            }
        }

        private async Task<Dictionary<string, ProtectionCount>> CountAsync(CancellationToken token)
        {
            await _Counting.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (DateTime.UtcNow < _CountsExpireUtc) return _Counts;
                Stopwatch watch = Stopwatch.StartNew();
                _Counts = await _Db.StorageAudit!.CountProtectionAsync(token).ConfigureAwait(false);
                TimeSpan cost = watch.Elapsed * _CountCostFactor;
                _CountsExpireUtc = DateTime.UtcNow + (cost > _CountLifetime ? cost : _CountLifetime);
                return _Counts;
            }
            finally
            {
                _Counting.Release();
            }
        }

        #endregion
    }
}
