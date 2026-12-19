namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Being the one controller that plans the background work. It ends when this is disposed, or the database connection is lost.
    /// </summary>
    public interface IStorageLeadership : IAsyncDisposable
    {
        /// <summary>
        /// Ask whether it still holds.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it does.</returns>
        Task<bool> IsHeldAsync(CancellationToken token = default);
    }
}
