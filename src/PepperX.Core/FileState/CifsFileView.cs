namespace PepperX.Core.FileState
{
    using System;
    using OpenCIFS.Server;

    /// <summary>
    /// The state of one SMB file as a server outside the cluster sees it.
    /// </summary>
    public sealed class CifsFileView
    {
        #region Public-Members

        /// <summary>
        /// The state; locks of NFS clients appear as locks of opens it does not list.
        /// </summary>
        public OpenCifsSharedFileState State { get; }

        /// <summary>
        /// Who marked the file for deletion, as the server that marked it named them; null when a controller did.
        /// </summary>
        public string? DeleteBy { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="state">The state.</param>
        /// <param name="deleteBy">Who marked the file for deletion.</param>
        /// <exception cref="ArgumentNullException">When the state is null.</exception>
        public CifsFileView(OpenCifsSharedFileState state, string? deleteBy)
        {
            State = state ?? throw new ArgumentNullException(nameof(state));
            DeleteBy = deleteBy;
        }

        #endregion
    }
}
