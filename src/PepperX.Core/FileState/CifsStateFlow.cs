namespace PepperX.Core.FileState
{
    using System;
    using System.Threading;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;

    /// <summary>
    /// Tells the SMB server that a CREATE was refused by an open it cannot see. The server reads a file's state, decides, and
    /// replaces the state; when the replace is refused it reads again. An open of another protocol is not part of the state: it
    /// has no SMB open, and a file marked for deletion would never lose its last one. So the refused replace leaves a mark in the
    /// call's own flow, and the next read of that flow answers with one open that shares nothing.
    /// </summary>
    public sealed class CifsStateFlow
    {
        #region Private-Members

        private readonly AsyncLocal<CifsStateFlowMark?> _Mark = new AsyncLocal<CifsStateFlowMark?>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public CifsStateFlow()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start a read. Call it from a method that is not asynchronous, so the mark stays in the caller's flow.
        /// </summary>
        /// <param name="file">The file.</param>
        /// <returns>The state to answer with when the flow's last replace of the file was refused by an unseen open, or null.</returns>
        public OpenCifsSharedFileState? Read(OpenCifsSharedFileKey file)
        {
            ArgumentNullException.ThrowIfNull(file);
            CifsStateFlowMark? mark = _Mark.Value;
            _Mark.Value = new CifsStateFlowMark();
            if (mark == null || !file.Equals(mark.Refused)) return null;
            // Access to everything and shared with nobody: no open that does more than read attributes gets past it.
            OpenCifsSharedOpen blocker = new OpenCifsSharedOpen("nfs:open", "nfs", 0x00010003U, 0U, false, Smb2OplockLevel.None, Guid.Empty, null, Smb2LeaseState.None, false, false);
            return OpenCifsSharedFileState.CreateEmpty(file, 0).WithOpen(blocker);
        }

        /// <summary>
        /// Note that a replace was refused by an open the state does not show.
        /// </summary>
        /// <param name="file">The file.</param>
        public void Refuse(OpenCifsSharedFileKey file)
        {
            CifsStateFlowMark? mark = _Mark.Value;
            if (mark != null) mark.Refused = file;
        }

        #endregion
    }
}
