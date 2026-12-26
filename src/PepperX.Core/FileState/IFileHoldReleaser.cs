namespace PepperX.Core.FileState
{
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A server that can let go of what its clients hold, in its own memory as well as in the state store.
    /// </summary>
    public interface IFileHoldReleaser
    {
        /// <summary>
        /// Let go of an open or of a lock owner's locks on a file. What is no longer held counts as let go.
        /// </summary>
        /// <param name="hold">What to release.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Null when the client holds it no more; else why not.</returns>
        Task<string?> ReleaseAsync(FileHoldRecord hold, CancellationToken token);
    }
}
