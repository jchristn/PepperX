namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Threading;

    /// <summary>
    /// One client connection to Warden's NFS listener, as seen from its calls.
    /// </summary>
    internal sealed class WardenNfsConnection
    {
        internal DateTime FirstUtc { get; } = DateTime.UtcNow;

        internal string? ClientAddress { get; }

        internal long LastMs
        {
            get
            {
                return Volatile.Read(ref _LastMs);
            }
        }

        internal long Calls
        {
            get
            {
                return Interlocked.Read(ref _Calls);
            }
        }

        internal long Denials
        {
            get
            {
                return Interlocked.Read(ref _Denials);
            }
        }

        /// <summary>
        /// The first identity that was accepted on the connection, or null.
        /// </summary>
        internal WardenNfsPrincipal? Principal
        {
            get
            {
                return Volatile.Read(ref _Principal);
            }
        }

        private long _LastMs = Environment.TickCount64;
        private long _Calls = 0;
        private long _Denials = 0;
        private WardenNfsPrincipal? _Principal = null;

        internal WardenNfsConnection(string? clientAddress)
        {
            ClientAddress = clientAddress;
        }

        internal void Note(WardenNfsPrincipal? principal, bool denied)
        {
            Volatile.Write(ref _LastMs, Environment.TickCount64);
            Interlocked.Increment(ref _Calls);
            if (denied) Interlocked.Increment(ref _Denials);
            if (principal != null && Volatile.Read(ref _Principal) == null) Interlocked.CompareExchange(ref _Principal, principal, null);
        }
    }
}
