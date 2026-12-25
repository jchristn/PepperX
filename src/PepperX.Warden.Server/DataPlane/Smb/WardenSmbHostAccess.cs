namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System;
    using System.Net;
    using System.Runtime.CompilerServices;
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

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_RemoteEndPoint")]
        private static extern IPEndPoint? RemoteEndPoint(OpenCifsServerHost host);
    }
}
