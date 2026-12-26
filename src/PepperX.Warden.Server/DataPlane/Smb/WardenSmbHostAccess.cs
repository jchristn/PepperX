namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System;
    using System.Net;
    using System.Runtime.CompilerServices;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;

    /// <summary>
    /// The client's address of an OpenCIFS host. OpenCIFS 0.3.1 knows it but gives it to callers only once a session is signed
    /// in, and Warden needs it for the sign-in itself: for the rate limit, and to audit a refused one. This reads the internal
    /// property. When a new OpenCIFS drops it, the address is unknown until then, sign-ins are limited per user name instead,
    /// and WardenSmbSuite fails.
    /// </summary>
    internal static class WardenSmbHostAccess
    {
        /// <summary>
        /// The client's end point, or null.
        /// </summary>
        /// <param name="host">Host.</param>
        /// <returns>End point, or null.</returns>
        public static IPEndPoint? ClientOf(OpenCifsServerHost? host)
        {
            if (host == null) return null;
            try
            {
                return RemoteEndPoint(host);
            }
            catch (MissingMemberException)
            {
                return null;
            }
        }

        /// <summary>
        /// Tell the clients of a connection that watch a folder of an added or removed name.
        /// </summary>
        /// <param name="host">Host, or null.</param>
        /// <param name="fullPath">Share and path, <c>\share\folder\name</c>.</param>
        /// <param name="folder">Whether the name is a folder.</param>
        /// <param name="action">Added or Removed.</param>
        public static void NameChanged(OpenCifsServerHost? host, string fullPath, bool folder, FileNotifyAction action)
        {
            if (host != null) Tell(() => PublishName(host, fullPath, folder, action));
        }

        /// <summary>
        /// Tell the clients of a connection that watch a folder of changed contents or attributes.
        /// </summary>
        /// <param name="host">Host, or null.</param>
        /// <param name="fullPath">Share and path.</param>
        /// <param name="filter">What changed.</param>
        public static void Modified(OpenCifsServerHost? host, string fullPath, FileNotifyChangeFilter filter)
        {
            if (host != null) Tell(() => PublishModified(host, fullPath, filter));
        }

        /// <summary>
        /// Tell the clients of a connection that watch a folder of a rename inside a share.
        /// </summary>
        /// <param name="host">Host, or null.</param>
        /// <param name="from">Share and old path.</param>
        /// <param name="to">Share and new path.</param>
        /// <param name="folder">Whether it is a folder.</param>
        /// <param name="ignoreCase">Whether the container ignores case.</param>
        public static void Renamed(OpenCifsServerHost? host, string from, string to, bool folder, bool ignoreCase)
        {
            if (host != null) Tell(() => PublishRename(host, from, to, folder, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        }

        // With a library version that no longer has the members, only notifications from outside the connection are off.
        private static void Tell(Action publish)
        {
            try
            {
                publish();
            }
            catch (MissingMemberException)
            {
            }
        }

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_RemoteEndPoint")]
        private static extern IPEndPoint? RemoteEndPoint(OpenCifsServerHost host);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "PublishNameChangeNotification")]
        private static extern void PublishName(OpenCifsServerHost host, string fullPath, bool isDirectory, FileNotifyAction action);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "PublishModifiedNotification")]
        private static extern void PublishModified(OpenCifsServerHost host, string fullPath, FileNotifyChangeFilter filter);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "PublishRenameNotification")]
        private static extern void PublishRename(OpenCifsServerHost host, string oldFullPath, string newFullPath, bool isDirectory, StringComparison comparison);
    }
}
