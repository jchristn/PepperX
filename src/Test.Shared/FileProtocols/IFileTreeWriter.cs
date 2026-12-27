namespace Test.Shared.FileProtocols
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Something that writes a container the way a file client does (archive/FILE_PROTOCOLS_PLAN.md FP4.8): folders, files written
    /// at offsets and committed, truncation, modes, and symbolic links. The S3 client matrix and the object-view suites read
    /// what a writer made over the object protocols. <see cref="ServiceFileTreeWriter"/> writes through the controller's
    /// namespace and file data services and stands in for NFS until FP7; FP7 adds a writer that mounts the container over
    /// NFS and registers it in <see cref="FileTreeWriters"/>, and FP8 one for SMB.
    /// </summary>
    public interface IFileTreeWriter : IAsyncDisposable
    {
        /// <summary>
        /// Short name of the writer, used in case names and messages (for example <c>services</c> or <c>nfs41</c>).
        /// </summary>
        string Name { get; }

        /// <summary>
        /// Whether the writer can give a file a second name (hard links; Memory mode keeps none).
        /// </summary>
        bool SupportsHardLinks { get; }

        /// <summary>
        /// Create a folder. Its parent exists.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">Folder path, without a trailing slash.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task MakeDirectoryAsync(string container, string path, CancellationToken token);

        /// <summary>
        /// Write bytes into a file at an offset, creating the file when it does not exist, and commit them (NFS
        /// <c>FILE_SYNC</c> or <c>COMMIT</c>, SMB <c>FLUSH</c>) before returning. A write past the end leaves a hole.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">File path.</param>
        /// <param name="offset">Offset in the file.</param>
        /// <param name="data">Bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task WriteAsync(string container, string path, long offset, byte[] data, CancellationToken token);

        /// <summary>
        /// Set a file's size, cutting it or extending it with a hole, and commit.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">File path.</param>
        /// <param name="size">New size.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task TruncateAsync(string container, string path, long size, CancellationToken token);

        /// <summary>
        /// Change a file's or folder's permission bits.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">Path.</param>
        /// <param name="mode">Octal mode, for example <c>0755</c>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task SetModeAsync(string container, string path, string mode, CancellationToken token);

        /// <summary>
        /// Create a symbolic link.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">Path of the link.</param>
        /// <param name="target">Target the link names.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task SymlinkAsync(string container, string path, string target, CancellationToken token);

        /// <summary>
        /// Give a file a second name. Only when <see cref="SupportsHardLinks"/>.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="sourcePath">Existing file.</param>
        /// <param name="targetPath">New name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task LinkAsync(string container, string sourcePath, string targetPath, CancellationToken token);

        /// <summary>
        /// Remove a file or symbolic link name.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">Path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task RemoveAsync(string container, string path, CancellationToken token);
    }
}
