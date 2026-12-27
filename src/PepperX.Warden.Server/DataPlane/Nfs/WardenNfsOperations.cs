namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The NFS operations each OpenNFS interface method of <see cref="WardenNfsFileSystem"/> authorizes, by method name. The
    /// coverage suite (WardenCoverage) checks that every interface method the file system implements is listed here, that every
    /// operation listed has a row in <c>OperationScopeMap.NfsOperations</c>, and that every row there is used by some method.
    /// A method with an empty list reaches no container data itself (handles, verifiers, reference counts) or answers from what
    /// an earlier authorized call established.
    /// </summary>
    public static class WardenNfsOperations
    {
        #region Public-Members

        /// <summary>
        /// Interface method name to the operations it authorizes. Never null.
        /// </summary>
        public static IReadOnlyDictionary<string, IReadOnlyList<string>> ByMethod => _ByMethod.Value;

        #endregion

        #region Private-Members

        private static readonly Lazy<Dictionary<string, IReadOnlyList<string>>> _ByMethod = new Lazy<Dictionary<string, IReadOnlyList<string>>>(Build);

        #endregion

        #region Private-Methods

        private static Dictionary<string, IReadOnlyList<string>> Build()
        {
            string[] none = Array.Empty<string>();
            Dictionary<string, IReadOnlyList<string>> d = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

            // INfsExportProvider and INfsMountAuthorization: the export list is filtered by Container:Read; MOUNT is authorized.
            d["GetExportsAsync"] = new[] { "MOUNT" };
            d["AuthorizeAsync"] = new[] { "MOUNT" };

            // IFileHandleProvider and its notifications: handles are sealed and opaque; every use of one is authorized by the
            // operation that carries it.
            d["CreateAsync"] = none;
            d["ResolveAsync"] = none;
            d["PathRenamedAsync"] = none;
            d["PathRemovedAsync"] = none;
            d["get_HandlesArePersistent"] = none;

            // INfsWriteVerifierProvider.
            d["GetWriteVerifier"] = none;

            // INfsFileSystem.
            d["GetPathInfoAsync"] = new[] { "GETATTR" };
            d["LookupPathAsync"] = new[] { "LOOKUP", "SNAPSHOT" };
            d["ReadDirectoryAsync"] = new[] { "READDIR" };
            d["ReadFileAsync"] = new[] { "READ" };
            d["ReadSymbolicLinkAsync"] = new[] { "READLINK" };
            d["WriteFileAsync"] = new[] { "WRITE" };
            d["CommitFileAsync"] = new[] { "COMMIT" };
            d["CreatePathAsync"] = new[] { "CREATE", "MKDIR" };
            d["CreateSymbolicLinkAsync"] = new[] { "SYMLINK" };
            d["CreateHardLinkAsync"] = new[] { "LINK" };
            d["DeletePathAsync"] = new[] { "REMOVE", "RMDIR" };
            d["RenamePathAsync"] = new[] { "RENAME" };
            d["SetAttributesAsync"] = new[] { "SETATTR" };

            // INfsObjectIdentity: parent lookups are authorized; membership and reference counts answer for objects the caller
            // already reached.
            d["GetParentAsync"] = new[] { "LOOKUPP" };
            d["CheckExportMembershipAsync"] = none;
            d["RetainObjectAsync"] = none;
            d["ReleaseObjectAsync"] = none;

            // INfsDirectoryPaging.
            d["ReadDirectoryPageAsync"] = new[] { "READDIR" };

            // INfsAccessControl: an OPEN is authorized as the reads and writes after it; ACCESS tells what would be. INfsSpaceInformation
            // tells every caller the same made-up size.
            d["CheckAccessAsync"] = new[] { "GETATTR", "READ", "WRITE", "CREATE", "REMOVE", "RENAME", "SNAPSHOT" };
            d["GetSpaceAsync"] = none;

            // INfsLocking: NLM and NFSv4 locks.
            d["ProcessLockAsync"] = new[] { "LOCK", "LOCKT", "LOCKU" };

            // INfsIdMapper.
            d["GetIdentityAsync"] = new[] { "GETOWNER" };
            d["SetIdentityAsync"] = new[] { "SETOWNER" };
            return d;
        }

        #endregion
    }
}
