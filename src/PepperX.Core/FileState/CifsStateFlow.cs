namespace PepperX.Core.FileState
{
    using System;
    using System.Net;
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
        private static readonly AsyncLocal<string[]?> _Rename = new AsyncLocal<string[]?>();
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
        /// Note who sent the CREATE the calling flow serves, for the people who read the list of open files.
        /// </summary>
        /// <param name="user">User name.</param>
        /// <param name="address">Address it connected from, or null.</param>
        public static void NameClient(string? user, IPAddress? address)
        {
            CifsStateFlowMark? mark = _Mark.Value;
            if (mark == null || mark.ClientName != null) return;
            if (address != null && address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            string name = String.IsNullOrEmpty(user) ? String.Empty : user;
            mark.ClientName = address == null ? name : name + "@" + address;
        }

        /// <summary>
        /// Who sent the CREATE the calling flow serves, or null.
        /// </summary>
        /// <returns>User and address.</returns>
        public static string? ClientName()
        {
            return _Mark.Value?.ClientName;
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

        /// <summary>
        /// The request that runs in this flow renames a file or folder. Its first lookup takes the path.
        /// </summary>
        /// <param name="path">Path in the share.</param>
        public static void BeginRename(string path)
        {
            _Rename.Value = new string[] { path };
        }

        /// <summary>
        /// The path that the request of this flow renames, once.
        /// </summary>
        /// <returns>Path in the share, or null.</returns>
        public static string? TakeRename()
        {
            string[]? rename = _Rename.Value;
            return rename == null ? null : Interlocked.Exchange(ref rename[0], null!);
        }

        #endregion
    }
}
