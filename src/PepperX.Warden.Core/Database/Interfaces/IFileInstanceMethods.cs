namespace PepperX.Warden.Core.Database.Interfaces
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Names of Warden's NFS servers on the nodes (<c>fileinstances</c>, FP9.8). System methods.
    /// </summary>
    public interface IFileInstanceMethods
    {
        /// <summary>
        /// Add an instance.
        /// </summary>
        /// <param name="instance">Instance.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        Task CreateAsync(FileInstance instance, CancellationToken token = default);

        /// <summary>
        /// Change an instance's host key and last use.
        /// </summary>
        /// <param name="instance">Instance.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        Task UpdateAsync(FileInstance instance, CancellationToken token = default);

        /// <summary>
        /// Every instance, oldest first.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Instances. Never null.</returns>
        Task<List<FileInstance>> ListAsync(CancellationToken token = default);

        /// <summary>
        /// Delete an instance.
        /// </summary>
        /// <param name="id">Instance ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        Task DeleteAsync(string id, CancellationToken token = default);
    }
}
