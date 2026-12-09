namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Concurrent;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// An in-memory <see cref="IRequestHistoryMethods"/> that keeps created entries and can be told to fail, for
    /// recorder tests that need no database. Only <see cref="CreateAsync"/> is implemented.
    /// </summary>
    public sealed class RecordingStore : IRequestHistoryMethods
    {
        /// <summary>
        /// Entries created so far.
        /// </summary>
        public ConcurrentQueue<RequestHistoryEntry> Created { get; } = new ConcurrentQueue<RequestHistoryEntry>();

        /// <summary>
        /// When true, <see cref="CreateAsync"/> throws.
        /// </summary>
        public bool Fail { get; set; } = false;

        /// <inheritdoc />
        public Task CreateAsync(RequestHistoryEntry entry, CancellationToken token = default)
        {
            if (Fail) throw new InvalidOperationException("store failure for tests");
            Created.Enqueue(entry);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<RequestHistoryEntry?> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<RequestHistoryEntry?> ReadAsync(string id, CancellationToken token = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<EnumerationResult<RequestHistoryEntry>> EnumerateAsync(string tenantId, RequestHistoryFilter? filter, EnumerationQuery? query, CancellationToken token = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<EnumerationResult<RequestHistoryEntry>> EnumerateAsync(RequestHistoryFilter? filter, EnumerationQuery? query, CancellationToken token = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<RequestHistorySummary> SummarizeAsync(string tenantId, RequestHistoryFilter filter, CancellationToken token = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<RequestHistorySummary> SummarizeAsync(RequestHistoryFilter filter, CancellationToken token = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<bool> DeleteAsync(string id, CancellationToken token = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<long> DeleteManyAsync(string tenantId, RequestHistoryFilter? filter, CancellationToken token = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<long> DeleteManyAsync(RequestHistoryFilter? filter, CancellationToken token = default)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public Task<long> PruneAsync(DateTime olderThanUtc, CancellationToken token = default)
        {
            throw new NotSupportedException();
        }
    }
}
