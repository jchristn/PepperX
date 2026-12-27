namespace PepperX.Core.FileState
{
    /// <summary>
    /// Outcome of registering an instance of a server outside the cluster.
    /// </summary>
    public sealed class FileStateRegistration
    {
        #region Public-Members

        /// <summary>
        /// False when the ID belongs to another server: the secret is not the one it was first registered with.
        /// </summary>
        public bool Accepted { get; }

        /// <summary>
        /// True when the instance was registered before.
        /// </summary>
        public bool Known { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="accepted">The secret matched, or the ID was new.</param>
        /// <param name="known">The instance was registered before.</param>
        public FileStateRegistration(bool accepted, bool known)
        {
            Accepted = accepted;
            Known = known;
        }

        #endregion
    }
}
