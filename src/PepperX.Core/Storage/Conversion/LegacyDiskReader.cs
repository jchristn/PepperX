namespace PepperX.Core.Storage.Conversion
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
    using PepperX.Core.Serialization;
    using PepperX.Core.Storage.Format;

    /// <summary>
    /// Reads the files of the Disk driver that PepperX had before storage nodes. Only the conversion uses it, and it changes nothing but when
    /// it is told to delete everything.
    /// </summary>
    public sealed class LegacyDiskReader
    {
        /// <summary>
        /// Root directory of the old files.
        /// </summary>
        public string Root { get; }

        private const string _ExtentExtension = ".pxe";
        private const string _ExpiryExtension = ".expiry";
        private const string _TempDirName = ".tmp";
        private const string _MultipartDirName = ".multipart";
        private const string _BackupDirName = ".backups";
        private const string _FunctionDirName = ".functions";
        private const string _ManifestFile = "container.json";
        private static readonly PepperXSerializer _Serializer = new PepperXSerializer();

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="root">Root directory of the old files.</param>
        public LegacyDiskReader(string root)
        {
            if (String.IsNullOrWhiteSpace(root)) throw new ArgumentNullException(nameof(root));
            Root = Path.GetFullPath(root);
        }

        /// <summary>
        /// Derive the extent that a file holds from its location.
        /// </summary>
        /// <param name="location">Location below the root, such as <c>ctr_1/ab/ext_2.pxe</c>.</param>
        /// <returns>Extent identifier.</returns>
        public static string ExtentIdOf(string location)
        {
            ArgumentNullException.ThrowIfNull(location);
            string name = location.Substring(location.LastIndexOf('/') + 1);
            return name.EndsWith(_ExtentExtension, StringComparison.Ordinal) ? name.Substring(0, name.Length - _ExtentExtension.Length) : name;
        }

        /// <summary>
        /// Name the place that an extent has on storage nodes. A location that is converted already stays as it is.
        /// </summary>
        /// <param name="location">Location below the root.</param>
        /// <returns>Location on storage nodes.</returns>
        public static string ConvertLocation(string location)
        {
            ArgumentNullException.ThrowIfNull(location);
            if (!location.EndsWith(_ExtentExtension, StringComparison.Ordinal)) return location;
            return location.Substring(0, location.IndexOf('/')) + "/" + ExtentIdOf(location);
        }

        /// <summary>
        /// Open an extent.
        /// </summary>
        /// <param name="location">Location below the root.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload with its header. The caller disposes it.</returns>
        public Task<ExtentPayloadStream> OpenAsync(string location, CancellationToken token = default)
        {
            return ExtentFormatReader.OpenPayloadAsync(Resolve(location), false, token);
        }

        /// <summary>
        /// Say whether a file exists.
        /// </summary>
        /// <param name="location">Location below the root.</param>
        /// <returns>True if it does.</returns>
        public bool Exists(string location)
        {
            return File.Exists(Resolve(location));
        }

        /// <summary>
        /// Read the expiry that was changed after an extent was written.
        /// </summary>
        /// <param name="location">Location of the extent.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null.</returns>
        public Task<ExtentExpiryRecord?> ReadExpiryRecordAsync(string location, CancellationToken token = default)
        {
            return ReadJsonAsync<ExtentExpiryRecord>(Path.ChangeExtension(Resolve(location), _ExpiryExtension), token);
        }

        /// <summary>
        /// Open a staged part or a backup export.
        /// </summary>
        /// <param name="location">Location below the root.</param>
        /// <returns>The bytes.</returns>
        public Stream OpenFile(string location)
        {
            return new FileStream(Resolve(location), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
        }

        /// <summary>
        /// Read every container manifest.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Manifests.</returns>
        public async Task<List<ContainerManifest>> ReadContainerManifestsAsync(CancellationToken token = default)
        {
            List<ContainerManifest> manifests = new List<ContainerManifest>();
            if (!Directory.Exists(Root)) return manifests;
            foreach (string directory in Directory.EnumerateDirectories(Root))
            {
                if (Path.GetFileName(directory).StartsWith('.')) continue;
                ContainerManifest? manifest = await ReadJsonAsync<ContainerManifest>(Path.Combine(directory, _ManifestFile), token).ConfigureAwait(false);
                if (manifest != null) manifests.Add(manifest);
            }
            return manifests;
        }

        /// <summary>
        /// Read the manifests of function libraries.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Manifests.</returns>
        public async Task<List<FunctionLibraryManifest>> ReadFunctionManifestsAsync(CancellationToken token = default)
        {
            List<FunctionLibraryManifest> manifests = new List<FunctionLibraryManifest>();
            string directory = Path.Combine(Root, _FunctionDirName);
            if (!Directory.Exists(directory)) return manifests;
            foreach (string path in Directory.EnumerateFiles(directory, "*.json"))
            {
                FunctionLibraryManifest? manifest = await ReadJsonAsync<FunctionLibraryManifest>(path, token).ConfigureAwait(false);
                if (manifest != null) manifests.Add(manifest);
            }
            return manifests;
        }

        /// <summary>
        /// List the backups that have an export.
        /// </summary>
        /// <returns>Backup identifiers.</returns>
        public List<string> ListBackupExports()
        {
            List<string> ids = new List<string>();
            string directory = Path.Combine(Root, _BackupDirName);
            if (!Directory.Exists(directory)) return ids;
            foreach (string path in Directory.EnumerateFiles(directory, "*.json")) ids.Add(Path.GetFileNameWithoutExtension(path));
            return ids;
        }

        /// <summary>
        /// Open a backup's export.
        /// </summary>
        /// <param name="backupId">Backup.</param>
        /// <returns>The bytes.</returns>
        public Stream OpenBackupExport(string backupId)
        {
            return OpenFile(_BackupDirName + "/" + backupId + ".json");
        }

        /// <summary>
        /// List every extent file.
        /// </summary>
        /// <returns>Locations below the root.</returns>
        public IEnumerable<string> ListExtents()
        {
            if (!Directory.Exists(Root)) yield break;
            foreach (string directory in Directory.EnumerateDirectories(Root))
            {
                if (Path.GetFileName(directory).StartsWith('.')) continue;
                foreach (string path in Directory.EnumerateFiles(directory, "*" + _ExtentExtension, SearchOption.AllDirectories))
                    yield return Path.GetRelativePath(Root, path).Replace(Path.DirectorySeparatorChar, '/');
            }
        }

        /// <summary>
        /// Delete the old files: container directories and the directories of the old driver. Anything else below the root stays.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        public void DeleteAll(CancellationToken token = default)
        {
            if (!Directory.Exists(Root)) return;
            foreach (string name in new string[] { _TempDirName, _MultipartDirName, _BackupDirName, _FunctionDirName })
            {
                string directory = Path.Combine(Root, name);
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
            foreach (string directory in Directory.GetDirectories(Root, Constants.ContainerIdPrefix + "*"))
            {
                token.ThrowIfCancellationRequested();
                Directory.Delete(directory, true);
            }
        }

        private static async Task<T?> ReadJsonAsync<T>(string path, CancellationToken token) where T : class
        {
            if (!File.Exists(path)) return null;
            return _Serializer.DeserializeJson<T>(await File.ReadAllTextAsync(path, token).ConfigureAwait(false));
        }

        private string Resolve(string location)
        {
            if (String.IsNullOrEmpty(location)) throw new ArgumentNullException(nameof(location));
            return Path.Combine(Root, location.Replace('/', Path.DirectorySeparatorChar));
        }
    }
}
