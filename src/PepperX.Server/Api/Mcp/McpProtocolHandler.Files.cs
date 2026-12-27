namespace PepperX.Server.Api.Mcp
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using Voltaic.Mcp;

    /// <summary>
    /// The MCP file tools (archive/FILE_PROTOCOLS_PLAN.md FP6.5, design/files/DX.md "MCP tools"): list a folder by page, stat a path,
    /// read a file by range, write a small file, delete files and folders, and list the 0.7.0 key renames. Paths, not object IDs, because an agent
    /// reasons in paths. Results are the REST bodies.
    /// </summary>
    public sealed partial class McpProtocolHandler
    {
        #region Private-Members

        private const string _EncodingAuto = "auto";
        private const string _EncodingText = "text";
        private const string _EncodingBase64 = "base64";

        #endregion

        #region Private-Methods

        private void RegisterFileTools()
        {
            Reg("pepperx_file_list", "List one folder of a container as NFS and SMB clients see it: folders and files by name, with size, modification time, owner, and permissions when includeAttributes is true. path is relative to the container root ('' for the root, 'reports/2026' for a folder). Page with continuationToken until endOfResults. Use it to explore a container's folder tree; use pepperx_object_enumerate to search keys across folders.", SchemaFileList(), async (a, ct) =>
            {
                FileSystemApiService files = RequireFiles();
                string container = RequireArg(a.Container, "container");
                FileResolution folder = await files.ResolveAsync(container, TrimPath(a.Path), true, ct).ConfigureAwait(false);
                FileEntryQuery query = new FileEntryQuery { IncludeAttributes = a.IncludeAttributes ?? true };
                if (a.MaxResults.HasValue) query.MaxResults = a.MaxResults.Value;
                if (!String.IsNullOrEmpty(a.ContinuationToken)) query.ContinuationToken = a.ContinuationToken;
                if (!String.IsNullOrEmpty(a.Prefix)) query.Prefix = a.Prefix;
                return Ok(await files.ListEntriesAsync(container, folder.Object.ObjectId, query, ct).ConfigureAwait(false));
            });

            Reg("pepperx_file_stat", "Read the file attributes of one path: kind (File, Directory, Symlink, StructuredValue), size, permissions as an octal string such as 0644, owner and group IDs, times, link count, Windows attributes, and the object ID. Links are not followed unless followSymlinks is true.", SchemaFileStat(), async (a, ct) =>
            {
                FileSystemApiService files = RequireFiles();
                return Ok(await files.ResolveAsync(RequireArg(a.Container, "container"), TrimPath(RequireArg(a.Path, "path")), a.FollowSymlinks, ct).ConfigureAwait(false));
            });

            Reg("pepperx_file_read", "Read bytes of a file by path, from offset for count bytes (at most Mcp.MaxInlineBytes). Returns text when the bytes are valid UTF-8 and encoding is 'auto' or 'text', otherwise dataBase64, plus eof true when the read reached the end. Read a large file in pieces by raising offset. A folder is an error; list it with pepperx_file_list.", SchemaFileRead(), async (a, ct) =>
            {
                FileSystemApiService files = RequireFiles();
                string container = RequireArg(a.Container, "container");
                string encoding = (a.Encoding ?? _EncodingAuto).ToLowerInvariant();
                if (encoding != _EncodingAuto && encoding != _EncodingText && encoding != _EncodingBase64) return Err("encoding must be auto, text, or base64.");
                long offset = a.Offset ?? 0;
                if (offset < 0) return Err("offset must be zero or greater.");
                long count = a.Count ?? _Settings.MaxInlineBytes;
                if (count < 0) return Err("count must be zero or greater.");
                count = Math.Min(count, _Settings.MaxInlineBytes);
                FileResolution file = await files.ResolveAsync(container, TrimPath(RequireArg(a.Path, "path")), true, ct).ConfigureAwait(false);
                FileDataRead read = await files.ReadDataAsync(container, file.Object.ObjectId, offset, (int)count, ct, String.Empty).ConfigureAwait(false);
                string? text = encoding == _EncodingBase64 ? null : Utf8OrNull(read.Data);
                if (encoding == _EncodingText && text == null) return Err("The bytes are not valid UTF-8; read them with encoding base64.");
                Dictionary<string, object?> result = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    { "Path", file.Path },
                    { "ObjectId", read.ObjectId },
                    { "Offset", read.Offset },
                    { "BytesRead", read.BytesRead },
                    { "Eof", read.Eof },
                    { "SizeBytes", read.SizeBytes },
                    { "ETag", read.ETag }
                };
                if (text != null) result["Text"] = text;
                else result["DataBase64"] = Convert.ToBase64String(read.Data);
                return Ok(result);
            });

            Reg("pepperx_file_write", "Write a small file by path (at most Mcp.MaxInlineBytes), creating missing folders when createParents is true. Without offset it replaces the whole file; with offset it writes those bytes into the file at that position and keeps the rest. Give text or dataBase64, not both; an empty text makes an empty file. The write is committed before the answer. Refuses a path that is a folder or a structured value. Returns the file's attributes.", SchemaFileWrite(), async (a, ct) =>
            {
                FileSystemApiService files = RequireFiles();
                string container = RequireArg(a.Container, "container");
                string path = TrimPath(RequireArg(a.Path, "path"));
                if (a.Text != null && a.DataBase64 != null) return Err("Give text or dataBase64, not both.");
                if (a.Text == null && a.DataBase64 == null) return Err("Give text or dataBase64 with the content; text \"\" writes an empty file.");
                byte[] data;
                try
                {
                    data = a.Text != null ? Encoding.UTF8.GetBytes(a.Text) : String.IsNullOrEmpty(a.DataBase64) ? Array.Empty<byte>() : Convert.FromBase64String(a.DataBase64);
                }
                catch (FormatException)
                {
                    return Err("dataBase64 is not valid base64.");
                }
                if (data.LongLength > _Settings.MaxInlineBytes) return Err("The content is " + data.LongLength + " bytes, over the MCP inline limit of " + _Settings.MaxInlineBytes + "; write it through the REST filesystem API.");
                if (a.Offset.HasValue && a.Offset.Value < 0) return Err("offset must be zero or greater.");

                long objectId = await FileIdForWriteAsync(files, container, path, a.CreateParents, a.Mode, ct).ConfigureAwait(false);
                long at = a.Offset ?? 0;
                FileWriteResult written = await files.WriteDataAsync(container, objectId, at, data, true, null, ct, String.Empty).ConfigureAwait(false);
                if (!a.Offset.HasValue && written.SizeBytes > data.LongLength)
                {
                    // Replacing the whole file: what lay past the new content goes.
                    await files.UpdateAttributesAsync(container, objectId, new FileAttributesUpdate { SizeBytes = data.LongLength }, null, ct, String.Empty).ConfigureAwait(false);
                }
                return Ok(await files.ReadObjectAsync(container, objectId, ct).ConfigureAwait(false));
            });

            Reg("pepperx_file_delete", "Delete files and folders by path, 1 to 1000 at once. A folder goes with everything in it, however much that is, and nothing asks again: list it with pepperx_file_list first. In a container without versioning the content is gone for good. Links are deleted, not followed. Answers when the delete has ended, or after 2 seconds with State Running and a JobId: then ask pepperx_file_delete_read until State is Completed, Cancelled, or Failed. Failures lists the names that were left and why (not found, open in another client, moved meanwhile); everything else goes.", SchemaFileDelete(), async (a, ct) =>
            {
                FileDeleteRequest request = new FileDeleteRequest();
                foreach (string path in a.Paths ?? throw new ArgumentException("paths is required.")) request.Entries.Add(new FileEntryReference { Path = path ?? String.Empty });
                return Ok(await RequireFiles().DeleteAsync(RequireArg(a.Container, "container"), request, ct).ConfigureAwait(false));
            });

            Reg("pepperx_file_delete_read", "How far a delete that pepperx_file_delete started is: State, the names Deleted and Failed so far, and the first 100 Failures.", SchemaFileDeleteJob(), async (a, ct) =>
                Ok(await RequireFiles().ReadDeleteAsync(RequireArg(a.Container, "container"), RequireArg(a.JobId, "jobId"), ct).ConfigureAwait(false)));

            Reg("pepperx_file_delete_cancel", "Stop a delete that pepperx_file_delete started. What is deleted stays deleted, the rest stays.", SchemaFileDeleteJob(), async (a, ct) =>
                Ok(await RequireFiles().CancelDeleteAsync(RequireArg(a.Container, "container"), RequireArg(a.JobId, "jobId"), ct).ConfigureAwait(false)));

            Reg("pepperx_key_renames", "List keys the 0.7.0 upgrade renamed so that every key is a valid file path (empty parts, '.' or '..' parts, NUL bytes, parts over 255 bytes, a key that was both a file and a folder). Each row has the container, oldKey, newKey, and rule. Use it when a client reports 404 for a key that used to exist.", SchemaKeyRenames(), async (a, ct) =>
            {
                KeyRenameQuery query = new KeyRenameQuery();
                if (!String.IsNullOrEmpty(a.Container)) query.Container = a.Container;
                if (a.MaxResults.HasValue) query.MaxResults = a.MaxResults.Value;
                if (!String.IsNullOrEmpty(a.ContinuationToken)) query.ContinuationToken = a.ContinuationToken;
                if (!query.Validate(out string? invalid)) return Err(invalid ?? "The query is malformed.");
                if (KeyRenames == null) return Ok(new EnumerationResult<KeyRename> { MaxResults = query.MaxResults, Objects = new List<KeyRename>(), EndOfResults = true, EndUtc = DateTime.UtcNow });
                return Ok(await KeyRenames.EnumerateAsync(query, ct).ConfigureAwait(false));
            });
        }

        private void RegisterHoldTools()
        {
            Reg("pepperx_file_hold_list", "List the files NFS and SMB clients have open and the byte ranges they have locked, on every node and every Warden, the oldest first. Each row has the id to release it with, kind (Open or Lock), protocol, clientId, client name, container, path, node, age, and for NFSv4 when the client was last seen. Use it when a file cannot be opened, locked, or deleted because another client holds it.", SchemaHoldList(), async (a, ct) =>
            {
                FileHoldQuery query = new FileHoldQuery();
                if (!String.IsNullOrEmpty(a.Kind))
                {
                    if (!Enum.TryParse(a.Kind, true, out FileHoldKindEnum kind) || !Enum.IsDefined(kind)) return Err("kind must be Open or Lock.");
                    query.Kind = kind;
                }
                if (!String.IsNullOrEmpty(a.Protocol))
                {
                    if (!Enum.TryParse(a.Protocol, true, out FileStateProtocolEnum protocol) || !Enum.IsDefined(protocol)) return Err("protocol must be Nfs or Smb.");
                    query.Protocol = protocol;
                }
                if (!String.IsNullOrEmpty(a.ClientId)) query.ClientId = a.ClientId;
                if (!String.IsNullOrEmpty(a.Container)) query.Containers = new List<string> { a.Container };
                if (a.MaxResults.HasValue) query.MaxResults = a.MaxResults.Value;
                if (!String.IsNullOrEmpty(a.ContinuationToken)) query.ContinuationToken = a.ContinuationToken;
                return Ok(await RequireFiles().EnumerateHoldsAsync(query, ct).ConfigureAwait(false));
            });

            Reg("pepperx_file_hold_release", "Release one open file or lock (id from pepperx_file_hold_list), or everything one client holds (clientId). Only for a client that is known to be gone: a client that is still there loses its lock without being asked, and another client can then change the file under it. Returns the outcome of each: Released, Pending (the server that serves the client has not answered yet), or Failed.", SchemaHoldRelease(), async (a, ct) =>
                Ok(await RequireFiles().ReleaseHoldsAsync(new FileHoldReleaseRequest { Id = a.Id, ClientId = a.ClientId, Reason = a.Reason }, "MCP client", ct).ConfigureAwait(false)));
        }

        // The file a write goes to: the existing one, or a new one (with its folders when asked).
        private static async Task<long> FileIdForWriteAsync(FileSystemApiService files, string container, string path, bool createParents, string? mode, CancellationToken token)
        {
            try
            {
                FileResolution existing = await files.ResolveAsync(container, path, true, token).ConfigureAwait(false);
                return existing.Object.ObjectId;
            }
            catch (PepperXException ex) when (ex.ErrorType == ApiErrorEnum.NotFound && !(ex is ContainerNotFoundException))
            {
                FileEntryCreateRequest create = new FileEntryCreateRequest { Path = path, Kind = FileKindEnum.File, CreateParents = createParents, Mode = mode, Exclusive = false };
                FileEntryCreateResult created = await files.CreateEntryAsync(container, 0, create, token).ConfigureAwait(false);
                return created.Entry.ObjectId;
            }
        }

        private FileSystemApiService RequireFiles()
        {
            return Files ?? throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "The filesystem API is not available on this node.");
        }

        private static string RequireArg(string? value, string name)
        {
            if (value == null) throw new ArgumentException(name + " is required.");
            return value;
        }

        private static string TrimPath(string? path)
        {
            return (path ?? String.Empty).Trim('/');
        }

        private static string? Utf8OrNull(byte[] data)
        {
            try
            {
                return new UTF8Encoding(false, true).GetString(data);
            }
            catch (DecoderFallbackException)
            {
                return null;
            }
        }

        private static object SchemaFileList()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    path = Prop("string", "Folder path relative to the root; '' or omitted for the root."),
                    prefix = Prop("string", "Only names that start with this."),
                    includeAttributes = Prop("boolean", "Add size, times, owner, and permissions to each entry. Defaults to true."),
                    maxResults = Prop("integer", "Maximum entries to return (1-1000). Defaults to 100."),
                    continuationToken = Prop("string", "ContinuationToken from the previous page, to fetch the next one.")
                },
                "container");
        }

        private static object SchemaFileStat()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    path = Prop("string", "Path relative to the container root."),
                    followSymlinks = Prop("boolean", "Follow links in the path. Defaults to false.")
                },
                "container", "path");
        }

        private static object SchemaFileDelete()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    paths = new { type = "array", items = new { type = "string" }, minItems = 1, maxItems = FileSystemApiService.MaxBatchEntries, description = "Paths of files and folders, relative to the container root." }
                },
                "container", "paths");
        }

        private static object SchemaFileDeleteJob()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    jobId = Prop("string", "JobId from pepperx_file_delete.")
                },
                "container", "jobId");
        }

        private static object SchemaFileRead()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    path = Prop("string", "File path relative to the container root."),
                    offset = Prop("integer", "First byte to read. Defaults to 0."),
                    count = Prop("integer", "Bytes to read. Defaults to and is capped at Mcp.MaxInlineBytes."),
                    encoding = new { type = "string", @enum = new[] { _EncodingAuto, _EncodingText, _EncodingBase64 }, description = "auto returns text for UTF-8 and base64 otherwise. Defaults to auto." }
                },
                "container", "path");
        }

        private static object SchemaFileWrite()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Container name."),
                    path = Prop("string", "File path relative to the container root."),
                    text = Prop("string", "Content as UTF-8 text."),
                    dataBase64 = Prop("string", "Content as base64, for bytes that are not text."),
                    offset = Prop("integer", "Write at this byte position instead of replacing the file."),
                    createParents = Prop("boolean", "Create missing folders on the way. Defaults to false."),
                    mode = Prop("string", "Permissions for a new file as an octal string such as 0644. Defaults to the container's.")
                },
                "container", "path");
        }

        private static object SchemaHoldList()
        {
            return Schema(
                new
                {
                    kind = Prop("string", "Only Open or only Lock."),
                    protocol = Prop("string", "Only Nfs or only Smb."),
                    clientId = Prop("string", "Only what this client holds."),
                    container = Prop("string", "Only files of this container."),
                    maxResults = Prop("integer", "Maximum results to return (1-1000). Defaults to 100."),
                    continuationToken = Prop("string", "ContinuationToken from the previous page, to fetch the next one.")
                });
        }

        private static object SchemaHoldRelease()
        {
            return Schema(
                new
                {
                    id = Prop("string", "Id of one open file or lock. Give this or clientId."),
                    clientId = Prop("string", "Release everything this client holds. Give this or id."),
                    reason = Prop("string", "Why, for the node's log (at most 256 characters).")
                });
        }

        private static object SchemaKeyRenames()
        {
            return Schema(
                new
                {
                    container = Prop("string", "Only this container."),
                    maxResults = Prop("integer", "Maximum results to return (1-1000). Defaults to 100."),
                    continuationToken = Prop("string", "ContinuationToken from the previous page, to fetch the next one.")
                });
        }

        #endregion
    }
}
