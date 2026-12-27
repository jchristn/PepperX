namespace PepperX.Warden.Server.Settings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// File protocols through Warden, system-wide (archive/FILE_PROTOCOLS_PLAN.md "Settings", F7, F10): which NFS and SMB
    /// authentication methods tenant administrators may turn on, whether mode bits are checked, and the range POSIX ids are allocated from.
    /// Each tenant then decides for itself, within these limits, on its File protocols page. Live.
    /// </summary>
    public class FilesSettings
    {
        /// <summary>
        /// Smallest POSIX id Warden allocates. Ids under 1000 are system accounts on most clients.
        /// </summary>
        public const long MinPosixId = 1000;

        /// <summary>
        /// Largest POSIX id Warden allocates: 2^31 - 2, which every client stores as a positive number and is not
        /// <c>nobody</c> (65534) or -1.
        /// </summary>
        public const long MaxPosixId = 2147483646;

        /// <summary>
        /// The NFS methods tenant administrators may allow or require: <c>Tls</c> (mutual TLS with a registered client
        /// certificate) and <c>Kerberos</c>. Default both. Removing one turns it off for every tenant at once: their saved
        /// settings are kept and come back when it is allowed again. AUTH_SYS alone is never a method (F7).
        /// </summary>
        public List<NfsAuthMethodEnum> AllowedNfsMethods
        {
            get
            {
                return _AllowedNfsMethods;
            }
            set
            {
                _AllowedNfsMethods = value ?? new List<NfsAuthMethodEnum>();
            }
        }

        /// <summary>
        /// The SMB sign-in methods tenant administrators may turn on: <c>AccessKey</c>, <c>Password</c>, and
        /// <c>Kerberos</c>, all by default. Removing one turns it off for every tenant at once, as for
        /// <see cref="AllowedNfsMethods"/>. Without <c>Kerberos</c> clients are not offered it when they connect.
        /// </summary>
        public List<SmbAuthMethodEnum> AllowedSmbMethods
        {
            get
            {
                return _AllowedSmbMethods;
            }
            set
            {
                _AllowedSmbMethods = value ?? new List<SmbAuthMethodEnum>();
            }
        }

        /// <summary>
        /// Whether Warden checks POSIX mode bits as a second layer under RBAC (F10), for NFS callers. Default false: RBAC alone decides, and
        /// mode bits are stored and shown but never refuse. Live.
        /// </summary>
        public bool EnforceModeBits { get; set; } = false;

        /// <summary>
        /// First POSIX uid allocated to a tenant's users and credentials (FP9.3). Ids are per tenant. 1000 to 2147483646,
        /// default 100000. Changing it affects only ids allocated afterwards.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1000 to 2147483646.</exception>
        public long PosixIdFirst
        {
            get
            {
                return _PosixIdFirst;
            }
            set
            {
                if (value < MinPosixId || value > MaxPosixId) throw new ArgumentOutOfRangeException(nameof(PosixIdFirst), "PosixIdFirst must be between " + MinPosixId + " and " + MaxPosixId + ".");
                _PosixIdFirst = value;
            }
        }

        /// <summary>
        /// Last POSIX uid allocated; a tenant that has used the whole range gets no more ids (an NFS caller without one is
        /// refused, and an administrator can still set ids by hand). 1000 to 2147483646, default 2147483646. Must not be
        /// below <see cref="PosixIdFirst"/>.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1000 to 2147483646.</exception>
        public long PosixIdLast
        {
            get
            {
                return _PosixIdLast;
            }
            set
            {
                if (value < MinPosixId || value > MaxPosixId) throw new ArgumentOutOfRangeException(nameof(PosixIdLast), "PosixIdLast must be between " + MinPosixId + " and " + MaxPosixId + ".");
                _PosixIdLast = value;
            }
        }

        private List<NfsAuthMethodEnum> _AllowedNfsMethods = new List<NfsAuthMethodEnum> { NfsAuthMethodEnum.Tls, NfsAuthMethodEnum.Kerberos };
        private List<SmbAuthMethodEnum> _AllowedSmbMethods = new List<SmbAuthMethodEnum> { SmbAuthMethodEnum.AccessKey, SmbAuthMethodEnum.Password, SmbAuthMethodEnum.Kerberos };
        private long _PosixIdFirst = 100000;
        private long _PosixIdLast = MaxPosixId;
    }
}
