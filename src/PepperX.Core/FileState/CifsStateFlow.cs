namespace PepperX.Core.FileState
{
    using System;
    using System.Threading;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;

    /// <summary>
    /// Tells OpenCIFS that a CREATE conflicts with an open it cannot see, such as one over NFS. OpenCIFS decides share modes from
    /// the state it read, and only asks the store again when a replacement is refused, so a store that refuses an open shows the
    /// same CREATE, once, a state in which the file is taken. The answer is then STATUS_SHARING_VIOLATION. The server's CREATE
    /// callback calls <see cref="Begin"/>: it runs in the request's own flow, which every later call of the request inherits.
    /// </summary>
    public static class CifsStateFlow
    {
        #region Private-Members

        // FILE_READ_DATA, FILE_WRITE_DATA, and DELETE.
        private const uint _AllAccess = 0x00010003U;
        private static readonly AsyncLocal<CifsStateFlowMark?> _Mark = new AsyncLocal<CifsStateFlowMark?>();

        #endregion

        #region Public-Methods

        /// <summary>
        /// A CREATE begins in the calling flow.
        /// </summary>
        public static void Begin()
        {
            _Mark.Value = new CifsStateFlowMark();
        }

        /// <summary>
        /// Whether the calling flow serves a CREATE.
        /// </summary>
        /// <returns>True when it does.</returns>
        public static bool IsCreate()
        {
            return _Mark.Value != null;
        }

        /// <summary>
        /// The state to show when the calling CREATE was refused for the file since its last read.
        /// </summary>
        /// <param name="file">File.</param>
        /// <returns>A state in which the file is taken, or null to read the real one.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="file"/> is null.</exception>
        public static OpenCifsSharedFileState? Read(OpenCifsSharedFileKey file)
        {
            ArgumentNullException.ThrowIfNull(file);
            CifsStateFlowMark? mark = _Mark.Value;
            if (mark == null || !file.Equals(mark.Refused)) return null;
            mark.Refused = null;
            return Taken(file);
        }

        /// <summary>
        /// Refuse the calling CREATE at its next read.
        /// </summary>
        /// <param name="file">File.</param>
        public static void Refuse(OpenCifsSharedFileKey file)
        {
            CifsStateFlowMark? mark = _Mark.Value;
            if (mark != null) mark.Refused = file;
        }

        /// <summary>
        /// A state in which another open uses the file and shares it with nobody. Only an open for attributes gets past it.
        /// </summary>
        /// <param name="file">File.</param>
        /// <returns>State.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="file"/> is null.</exception>
        public static OpenCifsSharedFileState Taken(OpenCifsSharedFileKey file)
        {
            ArgumentNullException.ThrowIfNull(file);
            OpenCifsSharedOpen blocker = new OpenCifsSharedOpen("nfs:open", "nfs", _AllAccess, 0U, false, Smb2OplockLevel.None, Guid.Empty, null, Smb2LeaseState.None, false, false);
            return OpenCifsSharedFileState.CreateEmpty(file, 0).WithOpen(blocker);
        }

        #endregion
    }
}
