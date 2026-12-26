namespace PepperX.Warden.Server.DataPlane.Smb
{
    using OpenCIFS.Protocol;

    /// <summary>
    /// One connection that may be watching a container, for <see cref="WardenSmbNotifier"/>.
    /// </summary>
    internal sealed class WardenSmbWatcher
    {
        private readonly WardenSmbConnection _Connection;
        private readonly WardenSmbFileSystem _Share;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="share">Its share of the container.</param>
        public WardenSmbWatcher(WardenSmbConnection connection, WardenSmbFileSystem share)
        {
            _Connection = connection;
            _Share = share;
        }

        /// <summary>
        /// Tell of an added or removed name.
        /// </summary>
        /// <param name="path">Path in the container.</param>
        /// <param name="folder">Whether it is a folder.</param>
        /// <param name="action">Added or Removed.</param>
        public void NameChanged(string path, bool folder, FileNotifyAction action)
        {
            WardenSmbHostAccess.NameChanged(_Connection.Host, PathOf(path), folder, action);
        }

        /// <summary>
        /// Tell of changed contents or attributes.
        /// </summary>
        /// <param name="path">Path in the container.</param>
        /// <param name="filter">What changed.</param>
        public void Modified(string path, FileNotifyChangeFilter filter)
        {
            WardenSmbHostAccess.Modified(_Connection.Host, PathOf(path), filter);
        }

        /// <summary>
        /// Tell of a rename.
        /// </summary>
        /// <param name="from">Old path in the container.</param>
        /// <param name="to">New path in the container.</param>
        /// <param name="folder">Whether it is a folder.</param>
        public void Renamed(string from, string to, bool folder)
        {
            WardenSmbHostAccess.Renamed(_Connection.Host, PathOf(from), PathOf(to), folder, !_Share.Capabilities.IsCaseSensitive);
        }

        // As OpenCIFS names it: \share\folder\name.
        private string PathOf(string path)
        {
            return "\\" + _Share.Container.Name + "\\" + path.Replace('/', '\\');
        }
    }
}
