namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// The node filesystem over WebSockets: the <c>FileResolve</c>, <c>FileObjectRead</c>, <c>FileAttributesUpdate</c>,
    /// <c>FileEntryList</c>, <c>FileEntryCreate</c>, <c>FileEntryDelete</c>, <c>FileRename</c>, <c>FileLink</c>,
    /// <c>FileDelete</c>, <c>FileDeleteRead</c>, <c>FileDeleteCancel</c>,
    /// <c>FileDataRead</c>, <c>FileDataWrite</c>, and <c>FileCommit</c> operations, and the same helpers as the REST client.
    /// The envelope's <c>Container</c> names the container; IDs and names go in <c>Body</c>, and bytes travel in
    /// <c>DataBase64</c>, bounded by the server's <c>Websocket.MaxMessageBytes</c>. See the Node filesystem section of
    /// docs/WEBSOCKETS_API.md.
    /// </summary>
    public sealed partial class PepperXWebsocketClient
    {
        #region Public-Methods-Files

        /// <summary>
        /// Resolve a path to its folder, name, and object (<c>FileResolve</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">Path from the root folder without a leading '/'; empty for the root folder.</param>
        /// <param name="followSymlinks">True follows links in every part, the last included.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The resolution, or null when a part of the path does not exist (404).</returns>
        /// <exception cref="NotADirectoryException">A part in the middle is a file (409).</exception>
        public async Task<FileResolution?> ResolvePathAsync(string container, string path, bool followSymlinks = false, CancellationToken token = default)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            Dictionary<string, object?> body = new Dictionary<string, object?> { { "Path", path } };
            if (followSymlinks) body["FollowSymlinks"] = true;
            WsResponseEnvelope response = await SendFileAsync(WsOperationEnum.FileResolve, container, body, null, token).ConfigureAwait(false);
            if (IsAbsent(response)) return null;
            return Require<FileResolution>(response);
        }

        /// <summary>
        /// Read a filesystem object's attributes (<c>FileObjectRead</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="objectId">Object ID, or <see cref="PepperXRestClient.RootFolderId"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The object, or null when the ID no longer names anything (404).</returns>
        public async Task<FileObject?> ReadFileObjectAsync(string container, long objectId, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendFileAsync(WsOperationEnum.FileObjectRead, container, IdBody(objectId), null, token).ConfigureAwait(false);
            if (IsAbsent(response)) return null;
            return Require<FileObject>(response);
        }

        /// <summary>
        /// Set attributes, truncate, or extend a filesystem object (<c>FileAttributesUpdate</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="objectId">Object ID, or <see cref="PepperXRestClient.RootFolderId"/>.</param>
        /// <param name="update">What to change; null properties keep their values.</param>
        /// <param name="ifMatch">Optional ETag the object must still have.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The object after the change.</returns>
        /// <exception cref="StaleObjectException">The ID no longer names anything (404).</exception>
        /// <exception cref="PreconditionFailedException">The ETag no longer matches (412).</exception>
        public async Task<FileObject> UpdateFileAttributesAsync(string container, long objectId, FileAttributesUpdate update, string? ifMatch = null, CancellationToken token = default)
        {
            if (update == null) throw new ArgumentNullException(nameof(update));
            JsonObject body = BodyOf(update, objectId);
            if (!String.IsNullOrEmpty(ifMatch)) body["IfMatch"] = ifMatch;
            WsResponseEnvelope response = await SendFileAsync(WsOperationEnum.FileAttributesUpdate, container, body, null, token).ConfigureAwait(false);
            return Require<FileObject>(response);
        }

        /// <summary>
        /// List one page of a folder (<c>FileEntryList</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="folderId">Folder object ID, or <see cref="PepperXRestClient.RootFolderId"/>.</param>
        /// <param name="query">Page size, continuation token, name prefix, and attributes; null for the first 100 names.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        /// <exception cref="StaleObjectException">The folder ID no longer names anything (404).</exception>
        /// <exception cref="NotADirectoryException">The ID names a file (409).</exception>
        public async Task<EnumerationResult<FileEntry>> EnumerateEntriesAsync(string container, long folderId, FileEntryQuery? query = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendFileAsync(WsOperationEnum.FileEntryList, container, BodyOf(query ?? new FileEntryQuery(), folderId), null, token).ConfigureAwait(false);
            return Require<EnumerationResult<FileEntry>>(response);
        }

        /// <summary>
        /// Enumerate every entry of a folder, following <see cref="EnumerationResult{T}.ContinuationToken"/> across pages.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="folderId">Folder object ID, or <see cref="PepperXRestClient.RootFolderId"/>.</param>
        /// <param name="query">Page size, prefix, and attributes; null for defaults. Not modified.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entries, in listing order.</returns>
        public IAsyncEnumerable<FileEntry> AllEntriesAsync(string container, long folderId, FileEntryQuery? query = null, CancellationToken token = default)
        {
            return StorageHelper.AllAsync<FileEntryQuery, FileEntry>((page, ct) => EnumerateEntriesAsync(container, folderId, page, ct), query, token);
        }

        /// <summary>
        /// Create a file, folder, or link in a folder (<c>FileEntryCreate</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="parentId">Folder object ID, or <see cref="PepperXRestClient.RootFolderId"/>.</param>
        /// <param name="request">What to create.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new entry, or the existing one when the request is not exclusive.</returns>
        /// <exception cref="AlreadyExistsException">The name exists (409).</exception>
        /// <exception cref="NameCaseConflictException">A case-insensitive container has the name in another case (409).</exception>
        /// <exception cref="InvalidKeyException">The name cannot be a file path (400).</exception>
        public async Task<FileEntry> CreateEntryAsync(string container, long parentId, FileEntryCreateRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            WsResponseEnvelope response = await SendFileAsync(WsOperationEnum.FileEntryCreate, container, BodyOf(request, parentId), null, token).ConfigureAwait(false);
            return Require<FileEntry>(response);
        }

        /// <summary>
        /// Create a folder and every missing folder on the way (<c>mkdir -p</c>), then read it.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">Folder path from the root folder.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The folder.</returns>
        /// <exception cref="AlreadyExistsException">A name on the way is a file or link (409).</exception>
        public async Task<FileObject> CreateDirectoriesAsync(string container, string path, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));
            FileEntry entry = await CreateEntryAsync(container, PepperXRestClient.RootFolderId, new FileEntryCreateRequest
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
        /// Remove a name from a folder (<c>FileEntryDelete</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="parentId">Folder object ID, or <see cref="PepperXRestClient.RootFolderId"/>.</param>
        /// <param name="name">The name to remove.</param>
        /// <param name="expectKind">File or Directory refuses the other kind; null removes either.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when removed; false when the name (or folder) does not exist (404).</returns>
        /// <exception cref="IsADirectoryException"><paramref name="expectKind"/> is File and the name is a folder (409).</exception>
        /// <exception cref="NotADirectoryException"><paramref name="expectKind"/> is Directory and the name is not a folder (409).</exception>
        public async Task<bool> RemoveEntryAsync(string container, long parentId, string name, FileKindEnum? expectKind = null, CancellationToken token = default)
        {
            if (name == null) throw new ArgumentNullException(nameof(name));
            if (expectKind.HasValue && expectKind.Value != FileKindEnum.File && expectKind.Value != FileKindEnum.Directory)
                throw new ArgumentException("expectKind must be File or Directory.", nameof(expectKind));
            Dictionary<string, object?> body = new Dictionary<string, object?> { { "ObjectId", WireId(parentId) }, { "Name", name } };
            if (expectKind.HasValue) body["ExpectKind"] = expectKind.Value.ToString();
            WsResponseEnvelope response = await SendFileAsync(WsOperationEnum.FileEntryDelete, container, body, null, token).ConfigureAwait(false);
            if (IsAbsent(response)) return false;
            Throw(response);
            return true;
        }

        /// <summary>
        /// Rename or move a name inside one container (<c>FileRename</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="request">Source, target, and whether to replace.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Where the object is now, and what it replaced.</returns>
        /// <exception cref="AlreadyExistsException">The target exists and Replace is false (409).</exception>
        /// <exception cref="RenameCycleException">A folder would move below itself (409).</exception>
        public async Task<FileRenameResult> RenameAsync(string container, FileRenameRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            WsResponseEnvelope response = await SendFileAsync(WsOperationEnum.FileRename, container, request, null, token).ConfigureAwait(false);
            return Require<FileRenameResult>(response);
        }

        /// <summary>
        /// Rename or move by paths (<c>FileRename</c> with <c>SourcePath</c> and <c>TargetPath</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="sourcePath">The path to move.</param>
        /// <param name="targetPath">The new path.</param>
        /// <param name="replace">True replaces an existing target of the same kind.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Where the object is now, and what it replaced.</returns>
        public Task<FileRenameResult> RenamePathAsync(string container, string sourcePath, string targetPath, bool replace = false, CancellationToken token = default)
        {
            if (sourcePath == null) throw new ArgumentNullException(nameof(sourcePath));
            if (targetPath == null) throw new ArgumentNullException(nameof(targetPath));
            return RenameAsync(container, new FileRenameRequest { SourcePath = sourcePath, TargetPath = targetPath, Replace = replace }, token);
        }

        /// <summary>
        /// Delete files, links, and folders with everything in them (<c>FileDelete</c>). The delete goes on in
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
            WsResponseEnvelope response = await SendFileAsync(WsOperationEnum.FileDelete, container, FileDeleteHelper.Body(entries), null, token).ConfigureAwait(false);
            return Require<FileDeleteStatus>(response);
        }

        /// <summary>
        /// How far a delete is (<c>FileDeleteRead</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="jobId"><see cref="FileDeleteStatus.JobId"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The status, or null when the container has no such delete (404).</returns>
        public async Task<FileDeleteStatus?> ReadFileDeleteAsync(string container, string jobId, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendFileAsync(WsOperationEnum.FileDeleteRead, container, new Dictionary<string, object?> { { "JobId", FileDeleteHelper.JobId(jobId) } }, null, token).ConfigureAwait(false);
            if (IsAbsent(response)) return null;
            return Require<FileDeleteStatus>(response);
        }

        /// <summary>
        /// Stop a delete (<c>FileDeleteCancel</c>). What is deleted stays deleted, and the rest stays. It stops
        /// within about a second; one that has ended is returned as it is.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="jobId"><see cref="FileDeleteStatus.JobId"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The status.</returns>
        /// <exception cref="PepperXException">The container has no such delete (404).</exception>
        public async Task<FileDeleteStatus> CancelFileDeleteAsync(string container, string jobId, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendFileAsync(WsOperationEnum.FileDeleteCancel, container, new Dictionary<string, object?> { { "JobId", FileDeleteHelper.JobId(jobId) } }, null, token).ConfigureAwait(false);
            return Require<FileDeleteStatus>(response);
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
        /// Add a hard link: another name for an object (<c>FileLink</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="request">The object and the new name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new entry.</returns>
        /// <exception cref="IsADirectoryException">The object is a folder (409).</exception>
        /// <exception cref="TooManyLinksException">The object has the most names it may have (409).</exception>
        public async Task<FileEntry> LinkAsync(string container, FileLinkRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            WsResponseEnvelope response = await SendFileAsync(WsOperationEnum.FileLink, container, request, null, token).ConfigureAwait(false);
            return Require<FileEntry>(response);
        }

        /// <summary>
        /// Read bytes from a file by offset (<c>FileDataRead</c>). A read at or past the end returns no bytes with
        /// <see cref="FileReadResult.Eof"/> true.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="objectId">File object ID.</param>
        /// <param name="offset">First byte to read.</param>
        /// <param name="count">Most bytes to read, 0 to <see cref="PepperXRestClient.MaxFileReadBytes"/>; the server's
        /// message size bounds it too.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The bytes, end-of-file flag, ETag, and size; null when the ID no longer names anything (404).</returns>
        /// <exception cref="IsADirectoryException">The ID names a folder (409).</exception>
        public async Task<FileReadResult?> ReadFileAsync(string container, long objectId, long offset, int count, CancellationToken token = default)
        {
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset), "offset must be zero or greater.");
            if (count < 0 || count > PepperXRestClient.MaxFileReadBytes) throw new ArgumentOutOfRangeException(nameof(count), "count must be 0 to " + PepperXRestClient.MaxFileReadBytes + ".");
            Dictionary<string, object?> body = new Dictionary<string, object?> { { "ObjectId", WireId(objectId) }, { "Offset", offset }, { "Count", count } };
            WsResponseEnvelope response = await SendFileAsync(WsOperationEnum.FileDataRead, container, body, null, token).ConfigureAwait(false);
            if (IsAbsent(response)) return null;
            FileReadResult result = Require<FileReadResult>(response);
            result.Data = String.IsNullOrEmpty(response.DataBase64) ? Array.Empty<byte>() : Convert.FromBase64String(response.DataBase64);
            if (result.ObjectId == 0) result.ObjectId = objectId;
            if (result.BytesRead == 0) result.BytesRead = result.Data.Length;
            return result;
        }

        /// <summary>
        /// Open a file as a seekable, read-only stream that reads by range (<c>FileDataRead</c>) as it is read.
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
        /// Write bytes into a file at an offset (<c>FileDataWrite</c>, the bytes in the envelope's <c>DataBase64</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="objectId">File object ID.</param>
        /// <param name="offset">Where the bytes go.</param>
        /// <param name="data">The bytes; the server's message size bounds them.</param>
        /// <param name="stable">True (default) commits before answering; false buffers the write on this connection's
        /// controller until <see cref="CommitFileAsync"/>.</param>
        /// <param name="ifMatch">Optional ETag the file must still have.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result.</returns>
        /// <exception cref="StaleObjectException">The ID no longer names anything (404).</exception>
        /// <exception cref="LockConflictException">A file protocol client holds a lock on the bytes (409).</exception>
        /// <exception cref="WriteBufferFullException">The controller's write-back buffer is full (503); retry.</exception>
        public async Task<FileWriteResult> WriteFileAsync(string container, long objectId, long offset, byte[] data, bool stable = true, string? ifMatch = null, CancellationToken token = default)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset), "offset must be zero or greater.");
            Dictionary<string, object?> body = new Dictionary<string, object?> { { "ObjectId", WireId(objectId) }, { "Offset", offset }, { "Stable", stable } };
            if (!String.IsNullOrEmpty(ifMatch)) body["IfMatch"] = ifMatch;
            WsResponseEnvelope response = await SendFileAsync(WsOperationEnum.FileDataWrite, container, body, Convert.ToBase64String(data), token).ConfigureAwait(false);
            return Require<FileWriteResult>(response);
        }

        /// <summary>
        /// Commit this controller's buffered writes for a file (<c>FileCommit</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="objectId">File object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The commit result.</returns>
        /// <exception cref="StaleObjectException">The ID no longer names anything (404).</exception>
        public async Task<FileCommitResponse> CommitFileAsync(string container, long objectId, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendFileAsync(WsOperationEnum.FileCommit, container, IdBody(objectId), null, token).ConfigureAwait(false);
            return Require<FileCommitResponse>(response);
        }

        /// <summary>
        /// Replace a file's content by path: create it when missing (and its folders, with
        /// <paramref name="createParents"/>), write the bytes at offset 0 committed, and truncate anything past them.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="path">File path from the root folder.</param>
        /// <param name="data">The new content.</param>
        /// <param name="createParents">True creates missing folders on the way.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result; <see cref="FileWriteResult.SizeBytes"/> is the new size.</returns>
        /// <exception cref="AlreadyExistsException">The path names a folder or link (409).</exception>
        public async Task<FileWriteResult> WriteFileByPathAsync(string container, string path, byte[] data, bool createParents = false, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));
            if (data == null) throw new ArgumentNullException(nameof(data));
            FileEntry entry = await CreateEntryAsync(container, PepperXRestClient.RootFolderId, new FileEntryCreateRequest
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
        /// <param name="count">Most bytes to read.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The bytes, or null when the path does not exist.</returns>
        public async Task<FileReadResult?> ReadFileByPathAsync(string container, string path, long offset, int count, CancellationToken token = default)
        {
            FileResolution? resolved = await ResolvePathAsync(container, path, true, token).ConfigureAwait(false);
            if (resolved == null) return null;
            return await ReadFileAsync(container, resolved.Object.ObjectId, offset, count, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods-Files

        private Task<WsResponseEnvelope> SendFileAsync(WsOperationEnum operation, string container, object body, string? dataBase64, CancellationToken token)
        {
            if (String.IsNullOrEmpty(container)) throw new ArgumentNullException(nameof(container));
            return SendAsync(operation, container, null, null, null, null, body, dataBase64, token);
        }

        private static object WireId(long objectId)
        {
            if (objectId < 0) throw new ArgumentOutOfRangeException(nameof(objectId), "The object ID must be zero (the root folder) or greater.");
            if (objectId == PepperXRestClient.RootFolderId) return "root";
            return objectId;
        }

        private static Dictionary<string, object?> IdBody(long objectId)
        {
            if (objectId < 0) throw new ArgumentOutOfRangeException(nameof(objectId), "The object ID must be zero (the root folder) or greater.");
            return new Dictionary<string, object?> { { "ObjectId", WireId(objectId) } };
        }

        private static JsonObject BodyOf(object fields, long objectId)
        {
            if (objectId < 0) throw new ArgumentOutOfRangeException(nameof(objectId), "The object ID must be zero (the root folder) or greater.");
            JsonObject body = new JsonObject { ["ObjectId"] = objectId == PepperXRestClient.RootFolderId ? JsonValue.Create("root") : JsonValue.Create(objectId) };
            JsonObject? source = JsonSerializer.SerializeToNode(fields, fields.GetType(), SdkJson.Options) as JsonObject;
            if (source == null) return body;
            foreach (KeyValuePair<string, JsonNode?> field in source)
            {
                if (String.Equals(field.Key, "ObjectId", StringComparison.Ordinal)) continue;
                body[field.Key] = field.Value?.DeepClone();
            }
            return body;
        }

        #endregion
    }
}
