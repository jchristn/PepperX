namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The SMB operations each OpenCIFS interface method Warden implements authorizes, by method name. The coverage suite
    /// (WardenCoverage) checks that every interface method is listed here, that every operation listed has a row in
    /// <c>OperationScopeMap.SmbOperations</c>, and that every row there is used by some method. A method with an empty list
    /// reaches no container data itself.
    /// </summary>
    public static class WardenSmbOperations
    {
        /// <summary>
        /// Interface method name to the operations it authorizes. Never null.
        /// </summary>
        public static IReadOnlyDictionary<string, IReadOnlyList<string>> ByMethod => _ByMethod.Value;

        private static readonly Lazy<Dictionary<string, IReadOnlyList<string>>> _ByMethod = new Lazy<Dictionary<string, IReadOnlyList<string>>>(Build);

        private static Dictionary<string, IReadOnlyList<string>> Build()
        {
            string[] none = Array.Empty<string>();
            Dictionary<string, IReadOnlyList<string>> d = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

            // IOpenCifsShareAuthorizer.
            d["AuthorizeAsync"] = new[] { "TREE_CONNECT" };

            // IOpenCifsFileSystem.
            d["get_Capabilities"] = none;
            d["GetVolumeInformationAsync"] = new[] { "QUERY_INFO" };
            // A path with a time in it also needs SNAPSHOT.
            d["LookupAsync"] = new[] { "QUERY_INFO", "CREATE:Share", "SNAPSHOT" };
            d["CreateAsync"] = new[] { "CREATE:Open", "CREATE:New", "CREATE:Write", "SET_INFO:Delete", "SNAPSHOT" };
            d["CloseAsync"] = none;
            d["ReadAsync"] = new[] { "READ" };
            d["WriteAsync"] = new[] { "WRITE" };
            d["FlushAsync"] = new[] { "FLUSH" };
            d["GetInformationAsync"] = new[] { "QUERY_INFO" };
            d["SetBasicInformationAsync"] = new[] { "SET_INFO" };
            d["SetEndOfFileAsync"] = new[] { "SET_INFO" };
            d["SetAllocationSizeAsync"] = new[] { "SET_INFO" };
            d["RenameAsync"] = new[] { "SET_INFO:Rename", "SET_INFO:Replace" };
            d["DeleteAsync"] = new[] { "SET_INFO:Delete" };
            d["EnumerateDirectoryAsync"] = new[] { "QUERY_DIRECTORY" };

            // IOpenCifsFileSystemPreviousVersions.
            d["LookupPreviousVersionAsync"] = new[] { "QUERY_INFO", "CREATE:Share", "SNAPSHOT" };
            d["EnumerateSnapshotsAsync"] = new[] { "QUERY_INFO", "SNAPSHOT" };

            // IOpenCifsSharedStateVolume.
            d["get_SharedStateVolumeId"] = none;

            // IOpenCifsSharedStateStore: a new lock is authorized; the rest keeps state of opens authorized before.
            d["RegisterInstanceAsync"] = none;
            d["RenewInstanceAsync"] = none;
            d["UnregisterInstanceAsync"] = none;
            d["ExpireInstancesAsync"] = none;
            d["GetFileStateAsync"] = none;
            d["TryReplaceFileStateAsync"] = new[] { "LOCK" };
            d["WaitForFileStateChangeAsync"] = none;
            d["SendBreakAsync"] = none;

            // IOpenCifsCredentialResolver and IOpenCifsKerberosAcceptor: before anyone is signed in.
            d["ResolveAsync"] = none;
            d["GetServiceKeysAsync"] = none;
            d["MapPrincipalAsync"] = none;
            return d;
        }
    }
}
