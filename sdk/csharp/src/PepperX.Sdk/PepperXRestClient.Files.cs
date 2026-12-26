namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// The node filesystem API (<c>/v1.0/containers/{container}/fs</c>): resolve paths, read and set attributes, list
    /// folders, create, remove, rename, and link names, and read and write bytes by offset. Objects are named by ID
    /// (<see cref="RootFolderId"/> for the root folder); the path helpers resolve a path first. See the Node filesystem
    /// API section of docs/REST_API.md.
    /// </summary>
    public sealed partial class PepperXRestClient
    {
        #region Public-Members

        /// <summary>
        /// The object ID that names a container's root folder in the filesystem methods (sent as <c>root</c>).
        /// </summary>
        public const long RootFolderId = 0;

        /// <summary>
        /// The most bytes one read by offset returns (64 MiB).
        /// </summary>
        public const int MaxFileReadBytes = 67108864;

        #endregion

        #region Private-Members

        private const string _FileEofHeader = "x-pepperx-eof";
        private const string _ChangeCounterHeader = "x-pepperx-change-counter";
        private const string _ObjectIdHeader = "x-pepperx-object-id";
        private const string _OctetStream = "application/octet-stream";

        #endregion

        #region Public-Methods-Files

        /// <summary>
        /// Resolve a path to its folder, name, and object (<c>GET .../fs/resolve</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">Path from the root folder without a leading '/', for example <c>reports/2026/q1.csv</c>;
        /// empty for the root folder.</param>
        /// <param name="followSymlinks">True follows links in every part, the last included; false (default) follows
        /// none, as <c>lstat</c> does.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The resolution, or null when a part of the path does not exist (404).</returns>
        /// <exception cref="NotADirectoryException">A part in the middle is a file (409).</exception>
        /// <exception cref="InvalidKeyException">The path cannot be a file path (400).</exception>
        public async Task<FileResolution?> ResolvePathAsync(string container, string path, bool followSymlinks = false, CancellationToken token = default)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            string url = FsPath(container, "/resolve") + "?path=" + Escape(path) + (followSymlinks ? "&followSymlinks=true" : String.Empty);
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                return await SendOrNullAsync<FileResolution>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read a filesystem object's attributes (<c>GET .../fs/objects/{id}</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="objectId">Object ID, or <see cref="RootFolderId"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The object, or null when the ID no longer names anything (404 StaleObject).</returns>
        public async Task<FileObject?> ReadFileObjectAsync(string container, long objectId, CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, FsObjectPath(container, objectId, String.Empty)))
            {
                return await SendOrNullAsync<FileObject>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Set attributes, truncate, or extend a filesystem object (<c>PATCH .../fs/objects/{id}</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="objectId">Object ID, or <see cref="RootFolderId"/>.</param>
        /// <param name="update">What to change; null properties keep their values.</param>
        /// <param name="ifMatch">Optional ETag the object must still have (<c>If-Match</c>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The object after the change.</returns>
        /// <exception cref="StaleObjectException">The ID no longer names anything (404).</exception>
        /// <exception cref="PreconditionFailedException">The ETag no longer matches (412).</exception>
        /// <exception cref="IsADirectoryException"><see cref="FileAttributesUpdate.SizeBytes"/> on a folder (409).</exception>
        /// <exception cref="NotAFileException"><see cref="FileAttributesUpdate.SizeBytes"/> on a structured value (409).</exception>
        public async Task<FileObject> UpdateFileAttributesAsync(string container, long objectId, FileAttributesUpdate update, string? ifMatch = null, CancellationToken token = default)
        {
            if (update == null) throw new ArgumentNullException(nameof(update));
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Patch, FsObjectPath(container, objectId, String.Empty)) { Content = JsonBody(update) })
            {
                if (!String.IsNullOrEmpty(ifMatch)) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
                return await SendAsync<FileObject>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// List one page of a folder (<c>POST .../fs/objects/{id}/entries/enumerate</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="folderId">Folder object ID, or <see cref="RootFolderId"/>.</param>
        /// <param name="query">Page size, continuation token, name prefix, and whether to include attributes; null for
        /// the first 100 names.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page. <see cref="EnumerationResult{T}.ContinuationToken"/> names the last entry returned.</returns>
        /// <exception cref="StaleObjectException">The folder ID no longer names anything (404).</exception>
        /// <exception cref="NotADirectoryException">The ID names a file (409).</exception>
        public async Task<EnumerationResult<FileEntry>> EnumerateEntriesAsync(string container, long folderId, FileEntryQuery? query = null, CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, FsObjectPath(container, folderId, "/entries/enumerate")) { Content = JsonBody(query ?? new FileEntryQuery()) })
            {
                return await SendAsync<EnumerationResult<FileEntry>>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Enumerate every entry of a folder, following <see cref="EnumerationResult{T}.ContinuationToken"/> across pages.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="folderId">Folder object ID, or <see cref="RootFolderId"/>.</param>
        /// <param name="query">Page size, prefix, and attributes; null for defaults. Not modified.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entries, in listing order.</returns>
        public IAsyncEnumerable<FileEntry> AllEntriesAsync(string container, long folderId, FileEntryQuery? query = null, CancellationToken token = default)
        {
            return StorageHelper.AllAsync<FileEntryQuery, FileEntry>((page, ct) => EnumerateEntriesAsync(container, folderId, page, ct), query, token);
        }

        /// <summary>
        /// Create a file, folder, or link in a folder (<c>POST .../fs/objects/{id}/entries</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="parentId">Folder object ID, or <see cref="RootFolderId"/>.</param>
        /// <param name="request">What to create.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new entry, or the existing one when <see cref="FileEntryCreateRequest.Exclusive"/> is false and the
        /// name exists with the same kind.</returns>
        /// <exception cref="AlreadyExistsException">The name exists (409).</exception>
        /// <exception cref="NameCaseConflictException">A case-insensitive container has the name in another case (409).</exception>
        /// <exception cref="InvalidKeyException">The name cannot be a file path (400).</exception>
        /// <exception cref="StaleObjectException">The folder ID no longer names anything (404).</exception>
        public async Task<FileEntry> CreateEntryAsync(string container, long parentId, FileEntryCreateRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, FsObjectPath(container, parentId, "/entries")) { Content = JsonBody(request) })
            {
                return await SendAsync<FileEntry>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Create a folder and every missing folder on the way (<c>mkdir -p</c>), then read it. A folder that exists is
        /// returned as it is.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">Folder path from the root folder, for example <c>reports/2026</c>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The folder.</returns>
        /// <exception cref="AlreadyExistsException">A name on the way is a file or link, not a folder (409).</exception>
        /// <exception cref="NotADirectoryException">A part in the middle is a file (409).</exception>
        public async Task<FileObject> CreateDirectoriesAsync(string container, string path, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));
            FileEntry entry = await CreateEntryAsync(container, RootFolderId, new FileEntryCreateRequest
            {
                Path = path,
                Kind = FileKindEnum.Directory,
                CreateParents = true,
                Exclusive = false
            }, token).ConfigureAwait(false);
            return await ReadFileObjectAsync(container, entry.ObjectId, token).ConfigureAwait(false)
                ?? throw new StaleObjectException(404, "Folder '" + path + "' was removed before it could be read.");
        }

        /// <summary>
        /// Remove a name from a folder (<c>DELETE .../fs/objects/{id}/entries?name=</c>). The object goes when its last
        /// name does.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="parentId">Folder object ID, or <see cref="RootFolderId"/>.</param>
        /// <param name="name">The name to remove.</param>
        /// <param name="expectKind"><see cref="FileKindEnum.File"/> or <see cref="FileKindEnum.Directory"/> refuses the
        /// other kind; null removes either.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when removed; false when the name (or folder) does not exist (404).</returns>
        /// <exception cref="PepperXException">A folder that is not empty, with <see cref="ApiErrorEnum.NotEmpty"/> (409).</exception>
        /// <exception cref="IsADirectoryException"><paramref name="expectKind"/> is File and the name is a folder (409).</exception>
        /// <exception cref="NotADirectoryException"><paramref name="expectKind"/> is Directory and the name is not a folder (409).</exception>
        public async Task<bool> RemoveEntryAsync(string container, long parentId, string name, FileKindEnum? expectKind = null, CancellationToken token = default)
        {
            if (name == null) throw new ArgumentNullException(nameof(name));
            if (expectKind.HasValue && expectKind.Value != FileKindEnum.File && expectKind.Value != FileKindEnum.Directory)
                throw new ArgumentException("expectKind must be File or Directory.", nameof(expectKind));
            string url = FsObjectPath(container, parentId, "/entries") + "?name=" + Escape(name) + (expectKind.HasValue ? "&expectKind=" + expectKind.Value.ToString() : String.Empty);
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Delete, url))
            using (HttpResponseMessage response = await SendRawAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
            {
                if (response.StatusCode == HttpStatusCode.NotFound) return false;
                await EnsureSuccessAsync(response, token).ConfigureAwait(false);
                return true;
            }
        }

        /// <summary>
        /// Rename or move a name inside one container (<c>POST .../fs/rename</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="request">Source, target, and whether to replace.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Where the object is now, and what it replaced.</returns>
        /// <exception cref="AlreadyExistsException">The target exists and <see cref="FileRenameRequest.Replace"/> is false (409).</exception>
        /// <exception cref="RenameCycleException">A folder would move below itself (409).</exception>
        /// <exception cref="ShareModeConflictException">A file protocol client holds the name open without delete sharing (409).</exception>
        public async Task<FileRenameResult> RenameAsync(string container, FileRenameRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, FsPath(container, "/rename")) { Content = JsonBody(request) })
            {
                return await SendAsync<FileRenameResult>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Rename or move by paths (<c>POST .../fs/rename</c> with <c>SourcePath</c> and <c>TargetPath</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="sourcePath">The path to move.</param>
        /// <param name="targetPath">The new path.</param>
        /// <param name="replace">True replaces an existing target of the same kind (a folder only when empty).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Where the object is now, and what it replaced.</returns>
        public Task<FileRenameResult> RenamePathAsync(string container, string sourcePath, string targetPath, bool replace = false, CancellationToken token = default)
        {
            if (sourcePath == null) throw new ArgumentNullException(nameof(sourcePath));
            if (targetPath == null) throw new ArgumentNullException(nameof(targetPath));
            return RenameAsync(container, new FileRenameRequest { SourcePath = sourcePath, TargetPath = targetPath, Replace = replace }, token);
        }

        /// <summary>
        /// Delete files, links, and folders with everything in them (<c>POST .../fs/delete</c>). The delete goes on in
        /// the server by itself. The answer comes when it has ended, or after 2 seconds while <see cref="FileDeleteStatus.State"/>
        /// is Queued or Running: then use <see cref="WaitForFileDeleteAsync"/>. A name that cannot be deleted is left and listed in
        /// <see cref="FileDeleteStatus.Failures"/>, without an exception, and everything else goes.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="entries">What to delete, 1 to 1000 entries.</param>
        /// <param name="token">Cancellation token for the call; it does not stop the delete.</param>
        /// <returns>How far the delete is.</returns>
        /// <exception cref="PepperXException">An entry is malformed, or is the root folder (400). Nothing is deleted.</exception>
        public async Task<FileDeleteStatus> DeleteFilesAsync(string container, IEnumerable<FileEntryReference> entries, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, FsPath(container, "/delete")) { Content = JsonBody(FileDeleteHelper.Body(entries)) })
            {
                return await SendAsync<FileDeleteStatus>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// How far a delete is (<c>GET .../fs/delete/{jobId}</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="jobId"><see cref="FileDeleteStatus.JobId"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The status, or null when the container has no such delete (404).</returns>
        public async Task<FileDeleteStatus?> ReadFileDeleteAsync(string container, string jobId, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, FsPath(container, "/delete/" + Uri.EscapeDataString(FileDeleteHelper.JobId(jobId)))))
            {
                return await SendOrNullAsync<FileDeleteStatus>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Stop a delete (<c>DELETE .../fs/delete/{jobId}</c>). What is deleted stays deleted, and the rest stays. It stops
        /// within about a second; one that has ended is returned as it is.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="jobId"><see cref="FileDeleteStatus.JobId"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The status.</returns>
        /// <exception cref="PepperXException">The container has no such delete (404).</exception>
        public async Task<FileDeleteStatus> CancelFileDeleteAsync(string container, string jobId, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Delete, FsPath(container, "/delete/" + Uri.EscapeDataString(FileDeleteHelper.JobId(jobId)))))
            {
                return await SendAsync<FileDeleteStatus>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read a delete until it has ended: Completed, Cancelled, or Failed. Check <see cref="FileDeleteStatus.State"/> and
        /// <see cref="FileDeleteStatus.Failed"/>.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="jobId"><see cref="FileDeleteStatus.JobId"/>.</param>
        /// <param name="timeout">How long to wait, or null to wait as long as it takes.</param>
        /// <param name="pollInterval">Time between two reads. Default 1 second.</param>
        /// <param name="progress">Receives the status after every read.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The status as it ended.</returns>
        /// <exception cref="TimeoutException">The delete has not ended in time. It goes on.</exception>
        /// <exception cref="PepperXException">The container has no such delete (404).</exception>
        public Task<FileDeleteStatus> WaitForFileDeleteAsync(string container, string jobId, TimeSpan? timeout = null, TimeSpan? pollInterval = null, IProgress<FileDeleteStatus>? progress = null, CancellationToken token = default)
        {
            return FileDeleteHelper.WaitAsync(ReadFileDeleteAsync, container, jobId, timeout, pollInterval, progress, token);
        }

        /// <summary>
        /// Read files and folders, with everything in them, as one zip archive (<c>POST .../fs/zip</c>), as a stream that the
        /// server writes while it is read. The caller disposes the stream. Links that leave the archive, structured values, and files
        /// that cannot be read are listed in its <c>NOT INCLUDED.txt</c>. A read throws when the server could not finish the
        /// archive; what was read until then is not one.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="entries">What to read, 1 to 1000 entries. An empty path is the whole container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The archive.</returns>
        /// <exception cref="PepperXException">An entry is malformed (400) or does not exist (404).</exception>
        public async Task<Stream> OpenZipAsync(string container, IEnumerable<FileEntryReference> entries, CancellationToken token = default)
        {
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, FsPath(container, "/zip")) { Content = JsonBody(FileDeleteHelper.Body(entries)) };
            HttpResponseMessage? response = null;
            try
            {
                response = await SendRawAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                await EnsureSuccessAsync(response, token).ConfigureAwait(false);
                return await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                response?.Dispose();
                request.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Add a hard link: another name for an object (<c>POST .../fs/link</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="request">The object and the new name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new entry.</returns>
        /// <exception cref="IsADirectoryException">The object is a folder (409).</exception>
        /// <exception cref="TooManyLinksException">The object has the most names it may have (409).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<FileEntry> LinkAsync(string container, FileLinkRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, FsPath(container, "/link")) { Content = JsonBody(request) })
            {
                return await SendAsync<FileEntry>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read bytes from a file by offset (<c>GET .../fs/objects/{id}/data?offset=&amp;count=</c>). A read at or past
        /// the end returns no bytes with <see cref="FileReadResult.Eof"/> true.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="objectId">File object ID.</param>
        /// <param name="offset">First byte to read.</param>
        /// <param name="count">Most bytes to read, 0 to <see cref="MaxFileReadBytes"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The bytes, end-of-file flag, and ETag; null when the ID no longer names anything (404).</returns>
        /// <exception cref="IsADirectoryException">The ID names a folder (409).</exception>
        public async Task<FileReadResult?> ReadFileAsync(string container, long objectId, long offset, int count, CancellationToken token = default)
        {
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset), "offset must be zero or greater.");
            if (count < 0 || count > MaxFileReadBytes) throw new ArgumentOutOfRangeException(nameof(count), "count must be 0 to " + MaxFileReadBytes + ".");
            string url = FsObjectPath(container, objectId, "/data") + "?offset=" + offset.ToString(CultureInfo.InvariantCulture) + "&count=" + count.ToString(CultureInfo.InvariantCulture);
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url))
            using (HttpResponseMessage response = await SendRawAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
            {
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                await EnsureSuccessAsync(response, token).ConfigureAwait(false);
                byte[] data = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                long headerId = LongHeader(response, _ObjectIdHeader);
                return new FileReadResult
                {
                    Data = data,
                    Eof = String.Equals(Header(response, _FileEofHeader), "true", StringComparison.OrdinalIgnoreCase),
                    ETag = RawHeader(response, "ETag"),
                    ObjectId = headerId != 0 ? headerId : objectId,
                    Offset = offset,
                    BytesRead = data.Length,
                    ChangeCounter = LongHeader(response, _ChangeCounterHeader)
                };
            }
        }

        /// <summary>
        /// Open a file as a seekable, read-only stream that reads by range as it is read. The length is the file's size
        /// when opened.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="objectId">File object ID.</param>
        /// <param name="token">Cancellation token for the open; each read takes its own.</param>
        /// <returns>The stream, or null when the ID no longer names anything (404).</returns>
        /// <exception cref="IsADirectoryException">The ID names a folder.</exception>
        public async Task<Stream?> OpenFileAsync(string container, long objectId, CancellationToken token = default)
        {
            FileObject? file = await ReadFileObjectAsync(container, objectId, token).ConfigureAwait(false);
            if (file == null) return null;
            if (file.Kind == FileKindEnum.Directory) throw new IsADirectoryException(409, "Object " + objectId + " is a folder. Read and write files; list a folder with EnumerateEntriesAsync.");
            return new FileRangeStream((offset, count, ct) => ReadFileAsync(container, objectId, offset, count, ct), objectId, file.SizeBytes);
        }

        /// <summary>
        /// Write bytes into a file at an offset (<c>PUT .../fs/objects/{id}/data?offset=&amp;stable=</c>). Past the end
        /// leaves a hole that reads as zeros.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="objectId">File object ID.</param>
        /// <param name="offset">Where the bytes go.</param>
        /// <param name="data">The bytes, at most 64 MiB.</param>
        /// <param name="stable">True (default) commits before answering. False buffers the write on the controller that
        /// took it; commit with <see cref="CommitFileAsync"/> on the same controller.</param>
        /// <param name="ifMatch">Optional ETag the file must still have (<c>If-Match</c>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result.</returns>
        /// <exception cref="StaleObjectException">The ID no longer names anything (404).</exception>
        /// <exception cref="IsADirectoryException">The ID names a folder (409).</exception>
        /// <exception cref="NotAFileException">The ID names a structured value (409).</exception>
        /// <exception cref="LockConflictException">A file protocol client holds a lock on the bytes (409).</exception>
        /// <exception cref="WriteBufferFullException">The controller's write-back buffer is full (503); retry.</exception>
        public async Task<FileWriteResult> WriteFileAsync(string container, long objectId, long offset, byte[] data, bool stable = true, string? ifMatch = null, CancellationToken token = default)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset), "offset must be zero or greater.");
            string url = FsObjectPath(container, objectId, "/data") + "?offset=" + offset.ToString(CultureInfo.InvariantCulture) + "&stable=" + (stable ? "true" : "false");
            ByteArrayContent content = new ByteArrayContent(data);
            content.Headers.ContentType = new MediaTypeHeaderValue(_OctetStream);
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, url) { Content = content })
            {
                if (!String.IsNullOrEmpty(ifMatch)) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
                return await SendAsync<FileWriteResult>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Commit this controller's buffered writes for a file as one change (<c>POST .../fs/objects/{id}/commit</c>).
        /// With nothing buffered it answers with the current values.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="objectId">File object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The commit result. A <see cref="FileCommitResponse.WriteVerifier"/> that differs from the one on the
        /// writes means they were lost: send them again.</returns>
        /// <exception cref="StaleObjectException">The ID no longer names anything (404).</exception>
        public async Task<FileCommitResponse> CommitFileAsync(string container, long objectId, CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, FsObjectPath(container, objectId, "/commit")))
            {
                return await SendAsync<FileCommitResponse>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Replace a file's content by path: create the file when it is missing (and its folders, with
        /// <paramref name="createParents"/>), write the bytes at offset 0 committed, and truncate anything past them.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">File path from the root folder.</param>
        /// <param name="data">The new content, at most 64 MiB.</param>
        /// <param name="createParents">True creates missing folders on the way.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result; <see cref="FileWriteResult.SizeBytes"/> is the new size.</returns>
        /// <exception cref="AlreadyExistsException">The path names a folder or link (409).</exception>
        /// <exception cref="PepperXException">A missing folder without <paramref name="createParents"/>, with
        /// <see cref="ApiErrorEnum.NotFound"/> (404).</exception>
        public async Task<FileWriteResult> WriteFileByPathAsync(string container, string path, byte[] data, bool createParents = false, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));
            if (data == null) throw new ArgumentNullException(nameof(data));
            FileEntry entry = await CreateEntryAsync(container, RootFolderId, new FileEntryCreateRequest
            {
                Path = path,
                Kind = FileKindEnum.File,
                CreateParents = createParents,
                Exclusive = false
            }, token).ConfigureAwait(false);
            FileWriteResult result = await WriteFileAsync(container, entry.ObjectId, 0, data, true, null, token).ConfigureAwait(false);
            if (result.SizeBytes > data.LongLength)
            {
                FileObject truncated = await UpdateFileAttributesAsync(container, entry.ObjectId, new FileAttributesUpdate { SizeBytes = data.LongLength }, null, token).ConfigureAwait(false);
                result.SizeBytes = truncated.SizeBytes;
                if (truncated.FileAttributes?.ChangeCounter != null) result.ChangeCounter = truncated.FileAttributes.ChangeCounter.Value;
                if (truncated.VersionId != null) result.VersionId = truncated.VersionId;
            }
            return result;
        }

        /// <summary>
        /// Read bytes from a file by path: resolve it (following links) and read by offset.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">File path from the root folder.</param>
        /// <param name="offset">First byte to read.</param>
        /// <param name="count">Most bytes to read, 0 to <see cref="MaxFileReadBytes"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The bytes, or null when the path does not exist.</returns>
        /// <exception cref="IsADirectoryException">The path names a folder (409).</exception>
        public async Task<FileReadResult?> ReadFileByPathAsync(string container, string path, long offset, int count, CancellationToken token = default)
        {
            FileResolution? resolved = await ResolvePathAsync(container, path, true, token).ConfigureAwait(false);
            if (resolved == null) return null;
            return await ReadFileAsync(container, resolved.Object.ObjectId, offset, count, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods-Files

        private string FsPath(string container, string relative)
        {
            if (String.IsNullOrEmpty(container)) throw new ArgumentNullException(nameof(container));
            return Path("/v1.0/containers/" + Escape(container) + "/fs" + relative);
        }

        private string FsObjectPath(string container, long objectId, string relative)
        {
            return FsPath(container, "/objects/" + ObjectRef(objectId) + relative);
        }

        private static string ObjectRef(long objectId)
        {
            if (objectId < 0) throw new ArgumentOutOfRangeException(nameof(objectId), "The object ID must be zero (the root folder) or greater.");
            return objectId == RootFolderId ? "root" : objectId.ToString(CultureInfo.InvariantCulture);
        }

        private static TimeSpan? RetryAfterOf(HttpResponseMessage response)
        {
            RetryConditionHeaderValue? retry = response.Headers.RetryAfter;
            if (retry == null) return null;
            if (retry.Delta.HasValue) return retry.Delta.Value;
            if (retry.Date.HasValue)
            {
                TimeSpan wait = retry.Date.Value - DateTimeOffset.UtcNow;
                return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
            }
            return null;
        }

        #endregion
    }
}
