namespace PepperX.Warden.Server.DataPlane
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;

    /// <summary>
    /// The file server a <see cref="FileStateInstanceClient"/> keeps registered with the nodes.
    /// </summary>
    internal interface IFileStateHost
    {
        /// <summary>
        /// The name to register under.
        /// </summary>
        /// <param name="refused">The name the nodes do not accept, because another server has it, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The identity.</returns>
        Task<FileStateIdentity> IdentifyAsync(string? refused, CancellationToken token);

        /// <summary>
        /// The server is registered. Its calls are refused until this returns: whatever it remembers from an earlier registration
        /// is no longer held and must be dropped here.
        /// </summary>
        /// <param name="instance">The registration.</param>
        /// <param name="again">Whether an earlier registration of this process was lost.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task RegisteredAsync(FileStateInstance instance, bool again, CancellationToken token);

        /// <summary>
        /// The registration of <see cref="RegisteredAsync"/> is in use.
        /// </summary>
        /// <param name="again">Whether an earlier registration of this process was lost.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task ReadyAsync(bool again, CancellationToken token);
    }
}
