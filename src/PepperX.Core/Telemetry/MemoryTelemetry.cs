namespace PepperX.Core.Telemetry
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Memory;

    /// <summary>
    /// Memory-mode instruments (M15-01), on <see cref="PepperXTelemetry.Meter"/>:
    /// <list type="bullet">
    /// <item><c>pepperx.memory.used_bytes</c> (By, gauge): accounted bytes (<c>used_memory</c>)</item>
    /// <item><c>pepperx.memory.limit_bytes</c> (By, gauge): the memory limit (<c>maxmemory</c>)</item>
    /// <item><c>pepperx.memory.rss_bytes</c> (By, gauge): the process working set (<c>used_memory_rss</c>)</item>
    /// <item><c>pepperx.memory.keys</c> ({key}, gauge; <c>pepperx.container</c>, <c>pepperx.value_type</c>)</item>
    /// <item><c>pepperx.memory.evictions</c> ({key}, counter; <c>pepperx.eviction_policy</c>)</item>
    /// <item><c>pepperx.memory.evicted_bytes</c> (By, counter; <c>pepperx.eviction_policy</c>)</item>
    /// <item><c>pepperx.memory.oom_rejections</c> ({write}, counter)</item>
    /// <item><c>pepperx.memory.keyspace.hits</c> and <c>pepperx.memory.keyspace.misses</c> ({lookup}, observable counters)</item>
    /// <item><c>pepperx.memory.expired_keys</c> and <c>pepperx.memory.expired_fields</c> ({key} and {field}, observable counters)</item>
    /// </list>
    /// Gauges and observable counters read the stores registered with <see cref="Register"/> (a server registers
    /// its store at start and removes it at stop), so recording costs nothing on the command path. Spans:
    /// <c>memory.eviction</c> per eviction pass and <c>memory.active_expiry</c> per active expiry pass that removed
    /// something (M15-03). Safe from any thread.
    /// </summary>
    public static class MemoryTelemetry
    {
        #region Public-Members

        /// <summary>
        /// Span name of an eviction pass.
        /// </summary>
        public const string EvictionSpanName = "memory.eviction";

        /// <summary>
        /// Span name of an active expiry pass that removed keys, hash fields, or set members.
        /// </summary>
        public const string ActiveExpirySpanName = "memory.active_expiry";

        #endregion

        #region Private-Members

        private const string TagContainer = "pepperx.container";
        private const string TagValueType = "pepperx.value_type";
        private const string TagPolicy = "pepperx.eviction_policy";

        private static readonly object _Sync = new object();
        private static readonly List<MemoryStore> _Stores = new List<MemoryStore>();
        private static readonly string[] _PolicyNames = BuildPolicyNames();
        private static readonly string[] _TypeNames = BuildTypeNames();

        private static readonly Counter<long> _Evictions = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.memory.evictions", "{key}", "Keys evicted to stay under the memory limit, by eviction policy.");
        private static readonly Counter<long> _EvictedBytes = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.memory.evicted_bytes", "By", "Accounted bytes released by eviction, by eviction policy.");
        private static readonly Counter<long> _OomRejections = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.memory.oom_rejections", "{write}", "Writes refused because they did not fit under the memory limit.");

        #endregion

        #region Constructors-and-Factories

        static MemoryTelemetry()
        {
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.memory.used_bytes", ObserveUsed, "By", "Accounted bytes held in memory (used_memory).");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.memory.limit_bytes", ObserveLimit, "By", "The memory limit (maxmemory).");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.memory.rss_bytes", ObserveRss, "By", "The process working set (used_memory_rss).");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.memory.keys", ObserveKeys, "{key}", "Keys held in memory, by container and value type.");
            PepperXTelemetry.Meter.CreateObservableCounter<long>("pepperx.memory.keyspace.hits", ObserveHits, "{lookup}", "Key lookups that found the key (keyspace_hits).");
            PepperXTelemetry.Meter.CreateObservableCounter<long>("pepperx.memory.keyspace.misses", ObserveMisses, "{lookup}", "Key lookups that did not find the key (keyspace_misses).");
            PepperXTelemetry.Meter.CreateObservableCounter<long>("pepperx.memory.expired_keys", ObserveExpiredKeys, "{key}", "Keys removed because their expiry passed, lazily or actively (expired_keys).");
            PepperXTelemetry.Meter.CreateObservableCounter<long>("pepperx.memory.expired_fields", ObserveExpiredFields, "{field}", "Hash fields and set members removed because their expiry passed (expired_subkeys).");
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Report a store's gauges until <see cref="Unregister"/>.
        /// </summary>
        /// <param name="store">Store.</param>
        public static void Register(MemoryStore store)
        {
            if (store == null) return;
            lock (_Sync)
            {
                if (!_Stores.Contains(store)) _Stores.Add(store);
            }
        }

        /// <summary>
        /// Stop reporting a store.
        /// </summary>
        /// <param name="store">Store.</param>
        public static void Unregister(MemoryStore store)
        {
            if (store == null) return;
            lock (_Sync)
            {
                _Stores.Remove(store);
            }
        }

        /// <summary>
        /// Search indexes across the registered stores (<c>pepperx.search.indexes</c>).
        /// </summary>
        /// <returns>Index count.</returns>
        internal static long SearchIndexCount()
        {
            long total = 0;
            foreach (MemoryStore store in Snapshot())
            {
                foreach (MemoryContainer container in store.GetContainers()) total += container.SearchIndexCount;
            }
            return total;
        }

        /// <summary>
        /// Key counts by lower-case value type across the registered stores.
        /// </summary>
        /// <returns>Type name to key count (types with keys only).</returns>
        public static Dictionary<string, long> KeysByType()
        {
            Dictionary<string, long> totals = new Dictionary<string, long>(StringComparer.Ordinal);
            Array types = Enum.GetValues(typeof(ValueTypeEnum));
            foreach (MemoryStore store in Snapshot())
            {
                foreach (MemoryContainer container in store.GetContainers())
                {
                    foreach (object t in types)
                    {
                        ValueTypeEnum type = (ValueTypeEnum)t;
                        long count = container.GetKeyCount(type);
                        if (count <= 0) continue;
                        string name = TypeName(type);
                        long current;
                        totals.TryGetValue(name, out current);
                        totals[name] = current + count;
                    }
                }
            }
            return totals;
        }

        /// <summary>
        /// Count an eviction under a policy.
        /// </summary>
        /// <param name="policy">The policy in force.</param>
        /// <param name="bytes">Accounted bytes released.</param>
        public static void RecordEviction(EvictionPolicyEnum policy, long bytes)
        {
            TagList tags = new TagList { { TagPolicy, PolicyName(policy) } };
            _Evictions.Add(1, tags);
            if (bytes > 0) _EvictedBytes.Add(bytes, tags);
        }

        /// <summary>
        /// Count a write refused for memory.
        /// </summary>
        public static void RecordOomRejection()
        {
            _OomRejections.Add(1);
        }

        /// <summary>
        /// The Redis name of a policy, from a cached table (no allocation).
        /// </summary>
        /// <param name="policy">Policy.</param>
        /// <returns>Redis name.</returns>
        public static string PolicyName(EvictionPolicyEnum policy)
        {
            int index = (int)policy;
            return index >= 0 && index < _PolicyNames.Length ? _PolicyNames[index] : EvictionPolicyNames.ToRedisName(policy);
        }

        /// <summary>
        /// The lower-case attribute value of a value type, from a cached table (no allocation).
        /// </summary>
        /// <param name="type">Value type.</param>
        /// <returns>Attribute value, for example <c>sortedset</c>.</returns>
        public static string TypeName(ValueTypeEnum type)
        {
            int index = (int)type;
            return index >= 0 && index < _TypeNames.Length ? _TypeNames[index] : type.ToString().ToLowerInvariant();
        }

        /// <summary>
        /// Start an eviction pass span, or null when nothing listens.
        /// </summary>
        /// <param name="policy">Policy.</param>
        /// <param name="growthBytes">Bytes the pass makes room for.</param>
        /// <returns>The activity, or null.</returns>
        public static Activity? StartEvictionPass(EvictionPolicyEnum policy, long growthBytes)
        {
            Activity? activity = PepperXTelemetry.StartActivity(EvictionSpanName);
            if (activity == null) return null;
            activity.SetTag(TagPolicy, PolicyName(policy));
            activity.SetTag("pepperx.growth_bytes", growthBytes);
            return activity;
        }

        /// <summary>
        /// Record an active expiry pass that removed something as a span over its run.
        /// </summary>
        /// <param name="startUtc">When the pass started.</param>
        /// <param name="elapsed">How long it ran.</param>
        /// <param name="result">What it did.</param>
        public static void RecordActiveExpiryPass(DateTime startUtc, TimeSpan elapsed, MemoryActiveExpiryResult result)
        {
            if (result == null) return;
            if (result.Expired + result.FieldsExpired + result.MembersExpired == 0) return;
            if (!PepperXTelemetry.ActivitySource.HasListeners()) return;
            Activity? activity = PepperXTelemetry.ActivitySource.StartActivity(ActiveExpirySpanName, ActivityKind.Internal, default(ActivityContext), null, null, new DateTimeOffset(startUtc, TimeSpan.Zero));
            if (activity == null) return;
            activity.SetTag("pepperx.expired_keys", result.Expired);
            activity.SetTag("pepperx.expired_fields", result.FieldsExpired);
            activity.SetTag("pepperx.expired_members", result.MembersExpired);
            activity.SetTag("pepperx.sampled", result.Sampled);
            activity.SetTag("pepperx.budget_exhausted", result.BudgetExhausted);
            activity.SetEndTime(startUtc + elapsed);
            activity.Dispose();
        }

        #endregion

        #region Private-Methods

        private static string[] BuildPolicyNames()
        {
            Array values = Enum.GetValues(typeof(EvictionPolicyEnum));
            int max = 0;
            foreach (object v in values) max = Math.Max(max, (int)v);
            string[] names = new string[max + 1];
            foreach (object v in values) names[(int)v] = EvictionPolicyNames.ToRedisName((EvictionPolicyEnum)v);
            return names;
        }

        private static string[] BuildTypeNames()
        {
            Array values = Enum.GetValues(typeof(ValueTypeEnum));
            int max = 0;
            foreach (object v in values) max = Math.Max(max, (int)v);
            string[] names = new string[max + 1];
            foreach (object v in values) names[(int)v] = v.ToString()!.ToLowerInvariant();
            return names;
        }

        private static List<MemoryStore> Snapshot()
        {
            lock (_Sync)
            {
                return new List<MemoryStore>(_Stores);
            }
        }

        private static IEnumerable<Measurement<long>> ObserveUsed()
        {
            List<Measurement<long>> list = new List<Measurement<long>>();
            List<MemoryStore> stores = Snapshot();
            if (stores.Count == 0) return list;
            long total = 0;
            foreach (MemoryStore store in stores) total += store.Accountant.UsedBytes;
            list.Add(new Measurement<long>(total));
            return list;
        }

        private static IEnumerable<Measurement<long>> ObserveLimit()
        {
            List<Measurement<long>> list = new List<Measurement<long>>();
            List<MemoryStore> stores = Snapshot();
            if (stores.Count == 0) return list;
            long total = 0;
            foreach (MemoryStore store in stores) total += store.MaxMemoryBytes;
            list.Add(new Measurement<long>(total));
            return list;
        }

        private static IEnumerable<Measurement<long>> ObserveRss()
        {
            List<Measurement<long>> list = new List<Measurement<long>>();
            if (Snapshot().Count == 0) return list;
            list.Add(new Measurement<long>(Environment.WorkingSet));
            return list;
        }

        private static IEnumerable<Measurement<long>> ObserveKeys()
        {
            List<Measurement<long>> list = new List<Measurement<long>>();
            Array types = Enum.GetValues(typeof(ValueTypeEnum));
            foreach (MemoryStore store in Snapshot())
            {
                foreach (MemoryContainer container in store.GetContainers())
                {
                    string name = container.GetName();
                    foreach (object t in types)
                    {
                        ValueTypeEnum type = (ValueTypeEnum)t;
                        long count = container.GetKeyCount(type);
                        if (count <= 0) continue;
                        list.Add(new Measurement<long>(count, new KeyValuePair<string, object?>(TagContainer, name), new KeyValuePair<string, object?>(TagValueType, TypeName(type))));
                    }
                }
            }
            return list;
        }

        private static IEnumerable<Measurement<long>> ObserveHits()
        {
            return Sum(s => s.Statistics.KeyspaceHits);
        }

        private static IEnumerable<Measurement<long>> ObserveMisses()
        {
            return Sum(s => s.Statistics.KeyspaceMisses);
        }

        private static IEnumerable<Measurement<long>> ObserveExpiredKeys()
        {
            return Sum(s => s.Statistics.ExpiredKeys);
        }

        private static IEnumerable<Measurement<long>> ObserveExpiredFields()
        {
            return Sum(s => s.Statistics.ExpiredFields);
        }

        private static IEnumerable<Measurement<long>> Sum(Func<MemoryStore, long> read)
        {
            List<Measurement<long>> list = new List<Measurement<long>>();
            List<MemoryStore> stores = Snapshot();
            if (stores.Count == 0) return list;
            long total = 0;
            foreach (MemoryStore store in stores) total += read(store);
            list.Add(new Measurement<long>(total));
            return list;
        }

        #endregion
    }
}
