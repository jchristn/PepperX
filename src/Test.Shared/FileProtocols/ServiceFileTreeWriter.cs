namespace Test.Shared.FileProtocols
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using FileAttributes = PepperX.Core.Models.FileAttributes;

    /// <summary>
    /// Writes a container through the controller's own namespace and file data services (archive/FILE_PROTOCOLS_PLAN.md FP3, FP2),
    /// the calls the NFS and SMB frontends make, so the object protocols can be checked against file-written content before
    /// the frontends exist (FP4.8). Not thread safe across one path.
    /// </summary>
    public sealed class ServiceFileTreeWriter : IFileTreeWriter
    {
        #region Public-Members

        /// <summary>
        /// Writer name.
        /// </summary>
        public string Name
        {
            get
            {
                return "services";
            }
        }

        /// <summary>
        /// Hard links exist in Durable mode only.
        /// </summary>
        public bool SupportsHardLinks
        {
            get
            {
                return _Target == TestTargetEnum.Durable;
            }
        }

        #endregion

        #region Private-Members

        private readonly FsNamespaceService _Namespace;
        private readonly FileDataService _FileData;
        private readonly TestTargetEnum _Target;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over a running test server.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <exception cref="ArgumentNullException">The server is null.</exception>
        /// <exception cref="InvalidOperationException">The server is not started.</exception>
        public ServiceFileTreeWriter(RestTestServer server)
        {
            if (server == null) throw new ArgumentNullException(nameof(server));
            _Namespace = server.Server.Namespace ?? throw new InvalidOperationException("The server has no namespace service; start it first.");
            _FileData = server.Server.FileData ?? throw new InvalidOperationException("The server has no file data service; start it first.");
            _Target = server.Target;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create a folder.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">Folder path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task MakeDirectoryAsync(string container, string path, CancellationToken token)
        {
            await _Namespace.CreateAsync(container, path, new FsCreateRequest { Kind = FsEntryKindEnum.Directory }, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Write and commit bytes at an offset, creating the file first when needed.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">File path.</param>
        /// <param name="offset">Offset.</param>
        /// <param name="data">Bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task WriteAsync(string container, string path, long offset, byte[] data, CancellationToken token)
        {
            long objectId = await ObjectIdAsync(container, path, true, token).ConfigureAwait(false);
            await _FileData.WriteAsync(objectId, offset, data, FileWriteStabilityEnum.Unstable, token).ConfigureAwait(false);
            await _FileData.CommitAsync(objectId, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Set a file's size and commit.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">File path.</param>
        /// <param name="size">Size.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task TruncateAsync(string container, string path, long size, CancellationToken token)
        {
            long objectId = await ObjectIdAsync(container, path, false, token).ConfigureAwait(false);
            await _FileData.SetSizeAsync(objectId, size, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Change permission bits.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">Path.</param>
        /// <param name="mode">Octal mode.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task SetModeAsync(string container, string path, string mode, CancellationToken token)
        {
            await _Namespace.SetAttributesAsync(container, path, new FileAttributes { Mode = mode }, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Create a symbolic link.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">Link path.</param>
        /// <param name="target">Target.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task SymlinkAsync(string container, string path, string target, CancellationToken token)
        {
            await _Namespace.CreateAsync(container, path, new FsCreateRequest { Kind = FsEntryKindEnum.Symlink, SymlinkTarget = target }, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Give a file a second name.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="sourcePath">Existing file.</param>
        /// <param name="targetPath">New name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="NotSupportedException">The target keeps no hard links.</exception>
        public async Task LinkAsync(string container, string sourcePath, string targetPath, CancellationToken token)
        {
            if (!SupportsHardLinks) throw new NotSupportedException("Memory mode keeps no hard links.");
            await _Namespace.LinkAsync(container, sourcePath, targetPath, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Remove a name.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">Path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task RemoveAsync(string container, string path, CancellationToken token)
        {
            await _Namespace.RemoveAsync(container, path, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Nothing to release: the services belong to the server.
        /// </summary>
        /// <returns>A completed task.</returns>
        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }

        #endregion

        #region Private-Methods

        private async Task<long> ObjectIdAsync(string container, string path, bool create, CancellationToken token)
        {
            FsEntry? entry = await _Namespace.LookupAsync(container, path, token).ConfigureAwait(false);
            if (entry == null)
            {
                if (!create) throw new InvalidOperationException("'" + path + "' does not exist in " + container + ".");
                entry = await _Namespace.CreateAsync(container, path, new FsCreateRequest { Kind = FsEntryKindEnum.File, Exclusive = false }, token).ConfigureAwait(false);
            }
            return entry.ObjectId;
        }

        #endregion
    }
}
