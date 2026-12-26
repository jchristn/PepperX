namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System.Threading.Tasks;
    using OpenCIFS.Server;

    /// <summary>
    /// The shared state of one file in <see cref="WardenSmbStateStore"/>. Guarded by the store's lock.
    /// </summary>
    internal sealed class WardenSmbStateEntry
    {
        /// <summary>
        /// Opens, locks, and the delete mark.
        /// </summary>
        public OpenCifsSharedFileState State { get; set; }

        /// <summary>
        /// The session that marked the file for deletion, or null. The delete runs when the last open closes, as this session.
        /// </summary>
        public WardenSmbSession? DeleteBy { get; set; } = null;

        /// <summary>
        /// Completed at the next change. Lock requests that wait listen on it.
        /// </summary>
        public TaskCompletionSource<bool> Changed { get; set; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="state">State.</param>
        public WardenSmbStateEntry(OpenCifsSharedFileState state)
        {
            State = state;
        }
    }
}
