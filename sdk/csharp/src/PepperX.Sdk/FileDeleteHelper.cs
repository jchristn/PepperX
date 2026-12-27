namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// What the REST and WebSocket clients share to delete files and folders.
    /// </summary>
    internal static class FileDeleteHelper
    {
        /// <summary>
        /// The body of a delete or zip request.
        /// </summary>
        /// <param name="entries">Files and folders.</param>
        /// <returns>Body.</returns>
        internal static Dictionary<string, object?> Body(IEnumerable<FileEntryReference> entries)
        {
            if (entries == null) throw new ArgumentNullException(nameof(entries));
            return new Dictionary<string, object?> { { "Entries", entries.ToList() } };
        }

        /// <summary>
        /// Check a job ID.
        /// </summary>
        /// <param name="jobId">Job ID.</param>
        /// <returns>The job ID.</returns>
        internal static string JobId(string jobId)
        {
            if (jobId == null) throw new ArgumentNullException(nameof(jobId));
            if (jobId.Length == 0) throw new ArgumentException("jobId must not be empty.", nameof(jobId));
            return jobId;
        }

        /// <summary>
        /// Read a delete until it has ended.
        /// </summary>
        /// <param name="read">Reads it.</param>
        /// <param name="container">Container name.</param>
        /// <param name="jobId">Job ID.</param>
        /// <param name="timeout">How long to wait, or null for as long as it takes.</param>
        /// <param name="pollInterval">Time between two reads, or null for 1 second.</param>
        /// <param name="progress">Receives the status after every read.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The status as it ended.</returns>
        internal static async Task<FileDeleteStatus> WaitAsync(Func<string, string, CancellationToken, Task<FileDeleteStatus?>> read, string container, string jobId, TimeSpan? timeout, TimeSpan? pollInterval, IProgress<FileDeleteStatus>? progress, CancellationToken token)
        {
            TimeSpan interval = pollInterval ?? TimeSpan.FromSeconds(1);
            if (interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(pollInterval), "pollInterval must be positive.");
            if (timeout.HasValue && timeout.Value < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout), "timeout must not be negative.");
            DateTime deadline = timeout.HasValue ? DateTime.UtcNow + timeout.Value : DateTime.MaxValue;
            while (true)
            {
                FileDeleteStatus status = await read(container, jobId, token).ConfigureAwait(false) ?? throw PepperXException.Create(ApiErrorEnum.NotFound, 404, "The container has no delete '" + jobId + "'.");
                progress?.Report(status);
                if (status.State != JobStateEnum.Queued && status.State != JobStateEnum.Running) return status;
                TimeSpan left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) throw new TimeoutException("The delete '" + jobId + "' is still " + status.State + ". It goes on.");
                await Task.Delay(left < interval ? left : interval, token).ConfigureAwait(false);
            }
        }
    }
}
