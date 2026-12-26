namespace PepperX.Core.FileState
{
    using System;
    using OpenCIFS.Server;

    /// <summary>
    /// One SMB file's state as <see cref="PostgresqlCifsSharedStateStore"/> read it, with whether some of its opens belong to
    /// instances whose lease lapsed.
    /// </summary>
    internal sealed class CifsStateRead
    {
        #region Internal-Members

        /// <summary>
        /// The state, with the opens of every instance.
        /// </summary>
        internal OpenCifsSharedFileState State { get; }

        /// <summary>
        /// The state without the opens and locks of lapsed instances; <see cref="State"/> when there are none.
        /// </summary>
        internal OpenCifsSharedFileState Live { get; }

        /// <summary>
        /// Who marked the file for deletion through a server outside the cluster, or null.
        /// </summary>
        internal string? DeleteBy { get; }

        /// <summary>
        /// NFS clients hold locks on the file, or may reclaim some.
        /// </summary>
        internal bool HasForeign { get; }

        /// <summary>
        /// Since when the opens and locks are held, and by whom.
        /// </summary>
        internal CifsHeldRows Held { get; }

        #endregion

        #region Constructors-and-Factories

        internal CifsStateRead(OpenCifsSharedFileState state, OpenCifsSharedFileState live, string? deleteBy, bool hasForeign, CifsHeldRows held)
        {
            State = state ?? throw new ArgumentNullException(nameof(state));
            Live = live ?? throw new ArgumentNullException(nameof(live));
            DeleteBy = deleteBy;
            HasForeign = hasForeign;
            Held = held ?? throw new ArgumentNullException(nameof(held));
        }

        #endregion
    }
}
