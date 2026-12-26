namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;

    /// <summary>
    /// Orders to release what a client holds, for the instances that serve the clients.
    /// </summary>
    public interface IFileHoldOrderStore
    {
        /// <summary>
        /// Add an order, or return the open one for the same hold.
        /// </summary>
        /// <param name="hold">What to release.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Order number.</returns>
        Task<long> AddAsync(FileHoldRecord hold, CancellationToken token);

        /// <summary>
        /// The orders these instances have not answered, oldest first. Only number, instance, protocol, and hold are set.
        /// </summary>
        /// <param name="instanceIds">Instances.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Orders.</returns>
        Task<IReadOnlyList<FileHoldOrder>> ListOpenAsync(IReadOnlyCollection<string> instanceIds, CancellationToken token);

        /// <summary>
        /// Read an order.
        /// </summary>
        /// <param name="orderId">Order number.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Order, or null.</returns>
        Task<FileHoldOrder?> ReadAsync(long orderId, CancellationToken token);

        /// <summary>
        /// Record an instance's answer. A second answer to an order changes nothing.
        /// </summary>
        /// <param name="orderId">Order number.</param>
        /// <param name="instanceId">Instance; another one's order is not answered.</param>
        /// <param name="failure">Null when the client holds it no more; else why not.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task AnswerAsync(long orderId, string instanceId, string? failure, CancellationToken token);

        /// <summary>
        /// Remove old orders, answered or not.
        /// </summary>
        /// <param name="before">Those made before this time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Orders removed.</returns>
        Task<int> PurgeAsync(DateTimeOffset before, CancellationToken token);
    }
}
