namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using System.Text;
    using OpenCIFS.Server;
    using OpenNFS.Server.State;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Services;

    /// <summary>
    /// An open, or the locks of one owner on one file, as a state store lists it.
    /// </summary>
    public sealed class FileHoldRecord
    {
        #region Public-Members

        /// <summary>
        /// Client protocol of an NFSv3 client, which has no client record.
        /// </summary>
        public const string NfsV3 = "nfs3";

        /// <summary>
        /// Client protocol of every SMB client.
        /// </summary>
        public const string SmbClient = "smb";

        /// <summary>
        /// Identifier: a hash of what names the state in its store.
        /// </summary>
        public string Id { get; }

        /// <summary>
        /// Open or Lock.
        /// </summary>
        public FileHoldKindEnum Kind { get; }

        /// <summary>
        /// Protocol.
        /// </summary>
        public FileStateProtocolEnum Protocol { get; }

        /// <summary>
        /// The client's key in the store.
        /// </summary>
        public string ClientKey { get; }

        /// <summary>
        /// The NFS open's key or the SMB open's ID; for an SMB lock the open it was taken through; null for an NFS lock.
        /// </summary>
        public string? OpenKey { get; }

        /// <summary>
        /// One of the owner's ranges, for an NFS lock; else null.
        /// </summary>
        public NfsStateLock? Lock { get; }

        /// <summary>
        /// The file, for SMB; else null.
        /// </summary>
        public OpenCifsSharedFileKey? SmbFile { get; }

        /// <summary>
        /// The file as an object, or null when the key does not say.
        /// </summary>
        public FileStateObjectReference? Target { get; }

        /// <summary>
        /// Protocol version or dialect family of the client.
        /// </summary>
        public string ClientProtocol { get; set; } = NfsV3;

        /// <summary>
        /// The client's identity in its record, or null when it has none.
        /// </summary>
        public string? Identity { get; set; } = null;

        /// <summary>
        /// Who the client is, when the server that serves it said so (SMB).
        /// </summary>
        public string? ClientName { get; set; } = null;

        /// <summary>
        /// The owner of an NFS open.
        /// </summary>
        public string? OwnerKey { get; set; } = null;

        /// <summary>
        /// Share access: 1 read, 2 write.
        /// </summary>
        public uint Access { get; set; } = 0;

        /// <summary>
        /// Share deny: 1 read, 2 write.
        /// </summary>
        public uint Deny { get; set; } = 0;

        /// <summary>
        /// The locked ranges.
        /// </summary>
        public List<FileStateRange> Ranges { get; } = new List<FileStateRange>();

        /// <summary>
        /// The instance that serves the client.
        /// </summary>
        public string InstanceId { get; set; } = String.Empty;

        /// <summary>
        /// The controller that recorded it.
        /// </summary>
        public string NodeId { get; set; } = String.Empty;

        /// <summary>
        /// Whether the instance's lease is current.
        /// </summary>
        public bool InstanceLive { get; set; } = true;

        /// <summary>
        /// When it was opened, or the ranges last changed.
        /// </summary>
        public DateTimeOffset SinceUtc { get; set; } = DateTimeOffset.UtcNow;

        /// <summary>
        /// When the client's record was last renewed, or null when it has none.
        /// </summary>
        public DateTimeOffset? LastSeenUtc { get; set; } = null;

        /// <summary>
        /// When the client's record expires, or null.
        /// </summary>
        public DateTimeOffset? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// An SMB open kept for a client whose connection was lost.
        /// </summary>
        public bool Detached { get; set; } = false;

        /// <summary>
        /// Whether a server outside the cluster serves the client.
        /// </summary>
        public bool IsRemote
        {
            get
            {
                return InstanceId.StartsWith(FileSystemApiService.RemoteInstancePrefix, StringComparison.Ordinal);
            }
        }

        #endregion

        #region Private-Members

        private const char _Separator = '\u001f';
        private const int _IdBytes = 16;

        #endregion

        #region Constructors-and-Factories

        private FileHoldRecord(string id, FileHoldKindEnum kind, FileStateProtocolEnum protocol, string clientKey, string? openKey, NfsStateLock? held, OpenCifsSharedFileKey? smbFile, FileStateObjectReference? target)
        {
            Id = id;
            Kind = kind;
            Protocol = protocol;
            ClientKey = clientKey;
            OpenKey = openKey;
            Lock = held;
            SmbFile = smbFile;
            Target = target;
        }

        /// <summary>
        /// An NFS open.
        /// </summary>
        /// <param name="open">Open.</param>
        /// <param name="target">Its file, or null.</param>
        /// <returns>Record.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="open"/> is null.</exception>
        public static FileHoldRecord Of(NfsStateOpen open, FileStateObjectReference? target)
        {
            ArgumentNullException.ThrowIfNull(open);
            return new FileHoldRecord(IdOf("open", FileStateSql.Nfs, open.OpenKey), FileHoldKindEnum.Open, FileStateProtocolEnum.Nfs, open.ClientKey, open.OpenKey, null, null, target)
            {
                OwnerKey = open.OwnerKey,
                Access = open.ShareAccess & 3U,
                Deny = open.ShareDeny & 3U,
                InstanceId = open.InstanceId
            };
        }

        /// <summary>
        /// The locks of an NFS lock owner on a file. The caller adds the ranges.
        /// </summary>
        /// <param name="held">One of its ranges.</param>
        /// <param name="target">Its file, or null.</param>
        /// <returns>Record.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="held"/> is null.</exception>
        public static FileHoldRecord Of(NfsStateLock held, FileStateObjectReference? target)
        {
            ArgumentNullException.ThrowIfNull(held);
            string file = target == null ? FileStateSql.Match(held.FileKey) : FileStateSql.SmbMatch(target);
            return new FileHoldRecord(IdOf("lock", FileStateSql.Nfs, held.ClientKey, held.OwnerKey, file), FileHoldKindEnum.Lock, FileStateProtocolEnum.Nfs, held.ClientKey, null, held, null, target)
            {
                InstanceId = held.InstanceId
            };
        }

        /// <summary>
        /// An SMB open, or the locks taken through it. The caller adds the ranges.
        /// </summary>
        /// <param name="kind">Open or Lock.</param>
        /// <param name="file">File.</param>
        /// <param name="open">Open.</param>
        /// <param name="target">The file as an object, or null.</param>
        /// <returns>Record.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public static FileHoldRecord Of(FileHoldKindEnum kind, OpenCifsSharedFileKey file, OpenCifsSharedOpen open, FileStateObjectReference? target)
        {
            ArgumentNullException.ThrowIfNull(file);
            ArgumentNullException.ThrowIfNull(open);
            return new FileHoldRecord(IdOf(kind == FileHoldKindEnum.Open ? "open" : "lock", FileStateSql.Smb, open.OpenId), kind, FileStateProtocolEnum.Smb, open.ClientGuid.ToString("N"), open.OpenId, null, file, target)
            {
                ClientProtocol = SmbClient,
                Access = kind == FileHoldKindEnum.Open ? FileStateAcrossProtocols.AccessOf(open) & 3U : 0U,
                Deny = kind == FileHoldKindEnum.Open ? ~open.ShareAccess & 3U : 0U,
                InstanceId = open.InstanceId,
                Detached = open.IsDetached
            };
        }

        #endregion

        #region Private-Methods

        private static string IdOf(params string[] parts)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(String.Join(_Separator, parts))), 0, _IdBytes).ToLowerInvariant();
        }

        #endregion
    }
}
