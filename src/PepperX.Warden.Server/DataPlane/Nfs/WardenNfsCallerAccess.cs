namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Runtime.CompilerServices;
    using OpenNFS.Server;

    /// <summary>
    /// The caller of the NFS call being served, which OpenNFS.Server 0.3.1 keeps for itself: its state store calls do not name
    /// the caller, and Warden must know which tenant they are for.
    /// </summary>
    internal static class WardenNfsCallerAccess
    {
        private const string _ScopeType = "OpenNFS.Server.Internal.NfsCallerContextScope, OpenNFS.Server";

        /// <summary>
        /// The caller of the call the current flow serves, or null outside of one.
        /// </summary>
        public static NfsCallerContext? Current
        {
            get
            {
                try
                {
                    return CurrentOf(null);
                }
                catch (Exception ex) when (ex is MissingMemberException || ex is TypeLoadException)
                {
                    return null;
                }
            }
        }

        [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "get_Current")]
        private static extern NfsCallerContext? CurrentOf([UnsafeAccessorType(_ScopeType)] object? scope);
    }
}
