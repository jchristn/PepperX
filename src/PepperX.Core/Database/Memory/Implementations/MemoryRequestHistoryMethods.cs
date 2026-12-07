namespace PepperX.Core.Database.Memory.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;

    /// <summary>
    /// Memory-mode request history (D24): a ring buffer of <see cref="MemoryStore.RequestHistoryCapacity"/>
    /// entries (default 10,000), oldest dropped first, never counted against the memory limit. Filtering,
    /// paging, and summaries follow the PostgreSQL implementation: lowercase method match, case-sensitive path
    /// substring, newest first, and gap-filled summary buckets.
    /// </summary>
    public sealed class MemoryRequestHistoryMethods : IRequestHistoryMethods
    {
        #region Public-Members

        /// <summary>
        /// Entries held.
        /// </summary>
        public int Count
        {
            get
            {
                lock (_Sync)
                {
                    return _ById.Count;
                }
            }
        }

        /// <summary>
        /// Estimated heap bytes of the entries held (the analytics live view's <c>RequestHistoryBytes</c>): a fixed
        /// overhead per entry plus two bytes per character of its strings and headers.
        /// </summary>
        public long EstimatedBytes
        {
            get
            {
                long bytes = 0;
                lock (_Sync)
                {
                    foreach (RequestHistoryEntry entry in _Order)
                    {
                        bytes += 512 + 2L * (entry.Url.Length + entry.Path.Length + (entry.RequestBody?.Length ?? 0) + (entry.ResponseBody?.Length ?? 0));
                        foreach (KeyValuePair<string, string> header in entry.RequestHeaders) bytes += 64 + 2L * (header.Key.Length + header.Value.Length);
                        foreach (KeyValuePair<string, string> header in entry.ResponseHeaders) bytes += 64 + 2L * (header.Key.Length + header.Value.Length);
                    }
                }
                return bytes;
            }
        }

        #endregion

        #region Private-Members

        private readonly MemoryStore _Store;
        private readonly object _Sync = new object();
        private readonly LinkedList<RequestHistoryEntry> _Order = new LinkedList<RequestHistoryEntry>();
        private readonly Dictionary<string, LinkedListNode<RequestHistoryEntry>> _ById = new Dictionary<string, LinkedListNode<RequestHistoryEntry>>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over a store (which holds the capacity).
        /// </summary>
        /// <param name="store">Store.</param>
        public MemoryRequestHistoryMethods(MemoryStore store)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add an entry (a copy), dropping the oldest entries beyond the capacity.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task CreateAsync(RequestHistoryEntry entry, CancellationToken token = default)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            int capacity = _Store.RequestHistoryCapacity;
            lock (_Sync)
            {
                if (_ById.ContainsKey(entry.Id)) throw new InvalidOperationException("Request history entry '" + entry.Id + "' already exists.");
                if (capacity <= 0) return Task.CompletedTask;
                _ById[entry.Id] = _Order.AddLast(Copy(entry, true));
                while (_ById.Count > capacity)
                {
                    LinkedListNode<RequestHistoryEntry> oldest = _Order.First!;
                    _Order.RemoveFirst();
                    _ById.Remove(oldest.Value.Id);
                }
            }

            return Task.CompletedTask;
        }

        /// <summary>
        /// Read an entry with its headers and bodies.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entry, or null.</returns>
        public Task<RequestHistoryEntry?> ReadAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            lock (_Sync)
            {
                LinkedListNode<RequestHistoryEntry>? node;
                return Task.FromResult(_ById.TryGetValue(id, out node) ? Copy(node.Value, true) : null);
            }
        }

        /// <summary>
        /// Filter and page entries, newest first, without headers or bodies.
        /// </summary>
        /// <param name="filter">Filter.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        public Task<RequestHistoryPage> EnumerateAsync(RequestHistoryFilter filter, CancellationToken token = default)
        {
            if (filter == null) throw new ArgumentNullException(nameof(filter));
            List<RequestHistoryEntry> matched = Select(filter, true);
            matched.Sort((a, b) => b.CreatedUtc.CompareTo(a.CreatedUtc));

            List<RequestHistoryEntry> entries = new List<RequestHistoryEntry>();
            int offset = (filter.PageNumber - 1) * filter.PageSize;
            for (int i = Math.Max(0, offset); i < matched.Count && entries.Count < filter.PageSize; i++) entries.Add(Copy(matched[i], false));

            return Task.FromResult(new RequestHistoryPage
            {
                Entries = entries,
                PageNumber = filter.PageNumber,
                PageSize = filter.PageSize,
                TotalCount = matched.Count
            });
        }

        /// <summary>
        /// Totals and gap-filled buckets over [from, to) (default: the last day).
        /// </summary>
        /// <param name="filter">Filter.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The summary.</returns>
        public Task<RequestHistorySummary> SummarizeAsync(RequestHistoryFilter filter, CancellationToken token = default)
        {
            if (filter == null) throw new ArgumentNullException(nameof(filter));
            DateTime from = AsUtc(filter.FromUtc ?? DateTime.UtcNow.AddDays(-1));
            DateTime to = AsUtc(filter.ToUtc ?? DateTime.UtcNow);
            List<RequestHistoryEntry> matched = Select(filter, false);

            RequestHistorySummary summary = new RequestHistorySummary();
            double totalMs = 0;
            foreach (RequestHistoryEntry entry in matched)
            {
                if (entry.CreatedUtc < from || entry.CreatedUtc >= to) continue;
                summary.TotalCount++;
                if (entry.StatusCode < 400) summary.TotalSuccess++;
                else summary.TotalFailure++;
                totalMs += entry.DurationMs;
            }

            summary.AverageDurationMs = summary.TotalCount > 0 ? totalMs / summary.TotalCount : 0;

            TimeSpan bucket = TimeSpan.FromMinutes(filter.BucketMinutes);
            if (bucket > TimeSpan.Zero)
            {
                for (DateTime start = from; start <= to - bucket; start = start + bucket)
                {
                    DateTime end = start + bucket;
                    RequestHistoryBucket b = new RequestHistoryBucket { BucketStartUtc = start, BucketEndUtc = end };
                    double bucketMs = 0;
                    long bucketCount = 0;
                    foreach (RequestHistoryEntry entry in matched)
                    {
                        if (entry.CreatedUtc < start || entry.CreatedUtc >= end) continue;
                        if (entry.StatusCode < 400) b.SuccessCount++;
                        else b.FailureCount++;
                        bucketMs += entry.DurationMs;
                        bucketCount++;
                    }

                    b.AverageDurationMs = bucketCount > 0 ? bucketMs / bucketCount : 0;
                    summary.Buckets.Add(b);
                }
            }

            return Task.FromResult(summary);
        }

        /// <summary>
        /// Delete an entry.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when deleted.</returns>
        public Task<bool> DeleteAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            lock (_Sync)
            {
                LinkedListNode<RequestHistoryEntry>? node;
                if (!_ById.TryGetValue(id, out node)) return Task.FromResult(false);
                _Order.Remove(node);
                _ById.Remove(id);
                return Task.FromResult(true);
            }
        }

        /// <summary>
        /// Delete every entry matching a filter.
        /// </summary>
        /// <param name="filter">Filter.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Entries deleted.</returns>
        public Task<int> DeleteManyAsync(RequestHistoryFilter filter, CancellationToken token = default)
        {
            if (filter == null) throw new ArgumentNullException(nameof(filter));
            int deleted = 0;
            lock (_Sync)
            {
                LinkedListNode<RequestHistoryEntry>? node = _Order.First;
                while (node != null)
                {
                    LinkedListNode<RequestHistoryEntry>? next = node.Next;
                    if (Matches(node.Value, filter, true))
                    {
                        _Order.Remove(node);
                        _ById.Remove(node.Value.Id);
                        deleted++;
                    }
                    node = next;
                }
            }

            return Task.FromResult(deleted);
        }

        /// <summary>
        /// Delete entries created before a time.
        /// </summary>
        /// <param name="olderThanUtc">Cutoff.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Entries deleted.</returns>
        public Task<int> PruneAsync(DateTime olderThanUtc, CancellationToken token = default)
        {
            DateTime cutoff = AsUtc(olderThanUtc);
            int deleted = 0;
            lock (_Sync)
            {
                LinkedListNode<RequestHistoryEntry>? node = _Order.First;
                while (node != null)
                {
                    LinkedListNode<RequestHistoryEntry>? next = node.Next;
                    if (node.Value.CreatedUtc < cutoff)
                    {
                        _Order.Remove(node);
                        _ById.Remove(node.Value.Id);
                        deleted++;
                    }
                    node = next;
                }
            }

            return Task.FromResult(deleted);
        }

        #endregion

        #region Private-Methods

        private List<RequestHistoryEntry> Select(RequestHistoryFilter filter, bool includeTimeRange)
        {
            List<RequestHistoryEntry> matched = new List<RequestHistoryEntry>();
            lock (_Sync)
            {
                foreach (RequestHistoryEntry entry in _Order)
                {
                    if (Matches(entry, filter, includeTimeRange)) matched.Add(entry);
                }
            }

            return matched;
        }

        private static bool Matches(RequestHistoryEntry entry, RequestHistoryFilter filter, bool includeTimeRange)
        {
            if (!String.IsNullOrEmpty(filter.Method) && !String.Equals(entry.Method.ToLowerInvariant(), filter.Method.ToLowerInvariant(), StringComparison.Ordinal)) return false;
            if (filter.StatusCode.HasValue && entry.StatusCode != filter.StatusCode.Value) return false;
            if (filter.Failed.HasValue && (entry.StatusCode >= 400) != filter.Failed.Value) return false;
            if (!String.IsNullOrEmpty(filter.PathContains) && entry.Path.IndexOf(filter.PathContains, StringComparison.Ordinal) < 0) return false;
            if (includeTimeRange && filter.FromUtc.HasValue && entry.CreatedUtc < AsUtc(filter.FromUtc.Value)) return false;
            if (includeTimeRange && filter.ToUtc.HasValue && entry.CreatedUtc > AsUtc(filter.ToUtc.Value)) return false;
            return true;
        }

        private static DateTime AsUtc(DateTime value)
        {
            if (value.Kind == DateTimeKind.Utc) return value;
            if (value.Kind == DateTimeKind.Unspecified) return DateTime.SpecifyKind(value, DateTimeKind.Utc);
            return value.ToUniversalTime();
        }

        private static RequestHistoryEntry Copy(RequestHistoryEntry source, bool includeBodies)
        {
            RequestHistoryEntry copy = new RequestHistoryEntry
            {
                Id = source.Id,
                Method = source.Method,
                Path = source.Path,
                Url = source.Url,
                StatusCode = source.StatusCode,
                DurationMs = source.DurationMs,
                SourceIp = source.SourceIp,
                RequestBodyBytes = source.RequestBodyBytes,
                RequestBodyTruncated = source.RequestBodyTruncated,
                ResponseBodyBytes = source.ResponseBodyBytes,
                ResponseBodyTruncated = source.ResponseBodyTruncated,
                CreatedUtc = AsUtc(source.CreatedUtc),
                CompletedUtc = source.CompletedUtc
            };

            if (includeBodies)
            {
                copy.RequestHeaders = new Dictionary<string, string>(source.RequestHeaders);
                copy.ResponseHeaders = new Dictionary<string, string>(source.ResponseHeaders);
                copy.RequestBody = source.RequestBody;
                copy.ResponseBody = source.ResponseBody;
            }

            return copy;
        }

        #endregion
    }
}
