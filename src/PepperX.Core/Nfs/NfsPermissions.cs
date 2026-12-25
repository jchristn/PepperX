namespace PepperX.Core.Nfs
{
    /// <summary>
    /// POSIX permission checks against mode bits (F10), as a Linux server makes them for NFS.
    /// </summary>
    internal static class NfsPermissions
    {
        #region Internal-Members

        /// <summary>
        /// Read permission.
        /// </summary>
        internal const int Read = 4;

        /// <summary>
        /// Write permission.
        /// </summary>
        internal const int Write = 2;

        /// <summary>
        /// Execute or search permission.
        /// </summary>
        internal const int Execute = 1;

        /// <summary>
        /// Set-user-ID bit.
        /// </summary>
        internal const int SetUid = 2048;

        /// <summary>
        /// Set-group-ID bit.
        /// </summary>
        internal const int SetGid = 1024;

        /// <summary>
        /// Sticky bit.
        /// </summary>
        internal const int Sticky = 512;

        /// <summary>
        /// Permission and special bits.
        /// </summary>
        internal const int ModeMask = 4095;

        #endregion

        #region Private-Members

        private const int _OwnerShift = 6;
        private const int _GroupShift = 3;
        private const int _AnyExecute = 73;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Whether an identity has every permission in <paramref name="want"/> on an object. Root passes, except that it
        /// executes a file only when some execute bit is set.
        /// </summary>
        /// <param name="who">Identity.</param>
        /// <param name="uid">Object owner.</param>
        /// <param name="gid">Object group.</param>
        /// <param name="mode">Object mode bits.</param>
        /// <param name="want">Wanted permissions (<see cref="Read"/>, <see cref="Write"/>, <see cref="Execute"/>).</param>
        /// <param name="isDirectory">True for a folder, which root may always search.</param>
        /// <returns>True when allowed.</returns>
        internal static bool Allows(NfsCallerIdentity who, long uid, long gid, int mode, int want, bool isDirectory)
        {
            if (who.IsRoot)
            {
                if ((want & Execute) == 0 || isDirectory) return true;
                return (mode & _AnyExecute) != 0;
            }
            int bits;
            if (who.Uid == uid) bits = (mode >> _OwnerShift) & 7;
            else if (who.InGroup(gid)) bits = (mode >> _GroupShift) & 7;
            else bits = mode & 7;
            return (bits & want) == want;
        }

        #endregion
    }
}
