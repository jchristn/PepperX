namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Memory.Implementations;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Memory;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;

    /// <summary>
    /// The memory surface of a node (M13-03, M14-02, M14-03): the memory report, the largest keys, and live
    /// changes of the limit, eviction policy, and sampling, shared by REST (<c>/v1.0/admin/memory</c>), WebSockets
    /// (<c>Memory</c>, <c>MemoryTopKeys</c>, <c>MemoryUpdate</c>), and MCP (<c>pepperx_memory_stats</c>,
    /// <c>pepperx_memory_top_keys</c>). On a Durable node the reports carry <c>Applicable: false</c> (Durable mode
    /// has no memory limit, D15) and an update is refused with <c>NotSupportedInMode</c>.
    /// </summary>
    public sealed class MemoryAdminService
    {
        #region Public-Members

        /// <summary>
        /// Whether the node runs in Memory mode.
        /// </summary>
        public bool Applicable
        {
            get
            {
                return _Store != null;
            }
        }

        /// <summary>
        /// Default number of keys <see cref="GetTopKeys"/> returns.
        /// </summary>
        public int DefaultTopKeys
        {
            get
            {
                return _DefaultTopKeys;
            }
            set
            {
                _DefaultTopKeys = Math.Clamp(value, 1, MaxTopKeys);
            }
        }

        /// <summary>
        /// Most keys <see cref="GetTopKeys"/> returns.
        /// </summary>
        public int MaxTopKeys
        {
            get
            {
                return _MaxTopKeys;
            }
            set
            {
                _MaxTopKeys = Math.Clamp(value, 1, 100000);
            }
        }

        /// <summary>
        /// Estimated bytes of the analytics store, set by the host when analytics runs in Memory mode.
        /// </summary>
        public Func<long>? AnalyticsBytes { get; set; } = null;

        /// <summary>
        /// Bound of the analytics store, set by the host when analytics runs in Memory mode.
        /// </summary>
        public Func<long>? AnalyticsMaxBytes { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly MemoryStore? _Store;
        private readonly IMetadataDatabaseDriver? _Db;
        private readonly SettingsUpdateService _Settings;
        private int _DefaultTopKeys = 20;
        private int _MaxTopKeys = 1000;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">The Memory store, or null on a Durable node.</param>
        /// <param name="db">Metadata driver (for the request history ring size), or null.</param>
        /// <param name="settings">Settings update service used for live changes.</param>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        public MemoryAdminService(MemoryStore? store, IMetadataDatabaseDriver? db, SettingsUpdateService settings)
        {
            _Store = store;
            _Db = db;
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The memory report: limit, usage, policy, per-type and per-container usage, and counters.
        /// </summary>
        /// <returns>Report; <c>Applicable</c> false on a Durable node.</returns>
        public MemoryStatisticsResponse GetMemory()
        {
            if (_Store == null) return MemoryStatisticsResponse.NotApplicable();
            MemoryStatisticsResponse response = MemoryStatisticsResponse.FromStore(_Store);
            if (_Db?.RequestHistory is MemoryRequestHistoryMethods history) response.RequestHistoryEntries = history.Count;
            if (AnalyticsBytes != null) response.AnalyticsBytes = AnalyticsBytes();
            if (AnalyticsMaxBytes != null) response.AnalyticsMaxBytes = AnalyticsMaxBytes();

            List<MemoryContainerUsage> containers = new List<MemoryContainerUsage>();
            foreach (MemoryContainer container in _Store.GetContainers())
            {
                MemoryContainerUsage usage = new MemoryContainerUsage
                {
                    Name = container.GetName(),
                    RespDatabaseIndex = container.ToContainer().RespDatabaseIndex,
                    Keys = container.EntryCount,
                    AccountedBytes = container.AccountedBytes
                };
                foreach (ValueTypeEnum type in Enum.GetValues<ValueTypeEnum>())
                {
                    long keys = container.GetKeyCount(type);
                    if (keys > 0) usage.KeysByType[type.ToString()] = keys;
                }
                containers.Add(usage);
            }
            containers.Sort((a, b) => String.CompareOrdinal(a.Name, b.Name));
            response.Containers = containers;
            return response;
        }

        /// <summary>
        /// The largest keys by accounted bytes, largest first. Scans every key once (an admin operation, like
        /// <c>redis-cli --bigkeys</c>); expired keys not yet reclaimed are skipped.
        /// </summary>
        /// <param name="count">Keys to return, 1 to <see cref="MaxTopKeys"/>; null for <see cref="DefaultTopKeys"/>.</param>
        /// <param name="container">Only this container, or null for all.</param>
        /// <param name="valueType">Only this value type, or null for all.</param>
        /// <returns>The keys; <c>Applicable</c> false on a Durable node.</returns>
        /// <exception cref="ArgumentException"><paramref name="count"/> is out of range.</exception>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public MemoryTopKeysResponse GetTopKeys(int? count, string? container, ValueTypeEnum? valueType)
        {
            int limit = count ?? _DefaultTopKeys;
            if (limit < 1 || limit > _MaxTopKeys) throw new ArgumentException("count must be from 1 to " + _MaxTopKeys + ".");
            if (_Store == null) return new MemoryTopKeysResponse { Applicable = false, Mode = ServerModeEnum.Durable.ToString() };

            List<MemoryContainer> scope = new List<MemoryContainer>();
            if (!String.IsNullOrEmpty(container))
            {
                MemoryContainer? named = _Store.GetContainerByName(container);
                if (named == null) throw new ContainerNotFoundException(container);
                scope.Add(named);
            }
            else
            {
                scope.AddRange(_Store.GetContainers());
            }

            long nowMs = _Store.Clock.UnixTimeMilliseconds;
            long scanned = 0;
            // A min-heap of the largest entries seen so far keeps the scan O(n log k).
            PriorityQueue<MemoryEntry, long> heap = new PriorityQueue<MemoryEntry, long>();
            Dictionary<MemoryEntry, string> names = new Dictionary<MemoryEntry, string>(ReferenceEqualityComparer.Instance);
            foreach (MemoryContainer c in scope)
            {
                string name = c.GetName();
                foreach (MemoryEntry entry in c.SnapshotEntries())
                {
                    if (entry.Removed || entry.IsExpiredAt(nowMs)) continue;
                    if (valueType.HasValue && entry.ValueType != valueType.Value) continue;
                    scanned++;
                    long bytes = entry.AccountedBytes;
                    if (heap.Count < limit)
                    {
                        heap.Enqueue(entry, bytes);
                        names[entry] = name;
                    }
                    else if (heap.TryPeek(out MemoryEntry? smallest, out long smallestBytes) && bytes > smallestBytes)
                    {
                        heap.Dequeue();
                        names.Remove(smallest!);
                        heap.Enqueue(entry, bytes);
                        names[entry] = name;
                    }
                }
            }

            List<MemoryKeyUsage> keys = new List<MemoryKeyUsage>(heap.Count);
            while (heap.Count > 0)
            {
                MemoryEntry entry = heap.Dequeue();
                keys.Add(new MemoryKeyUsage
                {
                    Container = names[entry],
                    Key = entry.Key,
                    ValueType = entry.ValueType.ToString(),
                    AccountedBytes = entry.AccountedBytes,
                    MemberCount = entry.ValueType == ValueTypeEnum.String ? 1 : entry.Value.MemberCount,
                    ExpiresUtc = entry.ExpiresUtc,
                    IdleSeconds = MemoryAccessClock.EstimateIdleMs(entry.LruClock, nowMs) / 1000
                });
            }
            keys.Reverse();

            return new MemoryTopKeysResponse
            {
                Applicable = true,
                Mode = ServerModeEnum.Memory.ToString(),
                KeysScanned = scanned,
                Keys = keys
            };
        }

        /// <summary>
        /// Change the limit, policy, or sampling live, as <c>CONFIG SET</c> does, and save it to the settings file.
        /// </summary>
        /// <param name="update">The change.</param>
        /// <returns>The memory report after the change.</returns>
        /// <exception cref="NotSupportedInModeException">The node runs in Durable mode.</exception>
        /// <exception cref="PepperXException">A field is out of range (400).</exception>
        public MemoryStatisticsResponse Update(MemoryUpdateRequest update)
        {
            if (_Store == null) throw new NotSupportedInModeException(ServerModeEnum.Durable, "Memory settings apply only in Memory mode; a Durable node has no memory limit (D15).");
            _Settings.Apply((update ?? new MemoryUpdateRequest()).ToSettingsUpdate());
            return GetMemory();
        }

        #endregion
    }
}
