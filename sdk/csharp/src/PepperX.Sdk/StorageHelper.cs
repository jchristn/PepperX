namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.CompilerServices;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// What the REST and WebSocket clients share for storage administration: waiting for a job, and reading every page.
    /// </summary>
    internal static class StorageHelper
    {
        #region Private-Members

        private static readonly TimeSpan _DefaultPollInterval = TimeSpan.FromSeconds(2);

        #endregion

        #region Internal-Methods

        internal static async Task<StorageJob> WaitForJobAsync(Func<string, CancellationToken, Task<StorageJob?>> read, string id, TimeSpan? timeout, TimeSpan? pollInterval, IProgress<StorageJob>? progress, CancellationToken token)
        {
            TimeSpan interval = pollInterval ?? _DefaultPollInterval;
            if (interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(pollInterval), "The poll interval must be positive.");
            if (timeout.HasValue && timeout.Value < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout), "The timeout must not be negative.");

            long started = Environment.TickCount64;
            while (true)
            {
                StorageJob job = await read(id, token).ConfigureAwait(false)
                    ?? throw PepperXException.Create(ApiErrorEnum.NotFound, 404, "Storage job '" + id + "' was not found.");
                progress?.Report(job);
                if (job.State == StorageJobStateEnum.Completed || job.State == StorageJobStateEnum.Failed || job.State == StorageJobStateEnum.Cancelled) return job;

                TimeSpan delay = interval;
                if (timeout.HasValue)
                {
                    TimeSpan left = timeout.Value - TimeSpan.FromMilliseconds(Environment.TickCount64 - started);
                    if (left <= TimeSpan.Zero) throw new TimeoutException("Storage job '" + id + "' is still " + job.State + " after " + timeout.Value + ".");
                    if (left < delay) delay = left;
                }
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
        }

        internal static async IAsyncEnumerable<T> AllAsync<TQuery, T>(Func<TQuery, CancellationToken, Task<EnumerationResult<T>>> enumerate, TQuery? query, [EnumeratorCancellation] CancellationToken token) where TQuery : EnumerationQuery, new()
        {
            TQuery page = query == null ? new TQuery() : (TQuery)query.Copy();
            while (true)
            {
                EnumerationResult<T> result = await enumerate(page, token).ConfigureAwait(false);
                foreach (T item in result.Objects) yield return item;
                if (result.EndOfResults || result.Objects.Count == 0) yield break;

                // Lists in another order than by creation give no token.
                page.Skip = String.IsNullOrEmpty(result.ContinuationToken) ? page.Skip + result.Objects.Count : 0;
                page.ContinuationToken = result.ContinuationToken;
            }
        }

        #endregion
    }
}
