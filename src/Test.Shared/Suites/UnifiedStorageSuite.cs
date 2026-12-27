namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// The unified storage model (archive/FILE_PROTOCOLS_PLAN.md FP1): object identity, container file settings, POSIX attributes,
    /// and the content forms (one extent, inline, piece list) behind the read and write services.
    /// </summary>
    public static class UnifiedStorageSuite
    {
        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "UnifiedStorage",
                displayName: "Unified storage model",
                cases: new List<TestCaseDescriptor>
                {
                    DbTest.StackCase("UnifiedStorage", "ObjectIdStable", "An object keeps its ID across overwrites; another key and a recreated key get new ones", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string containerId = await ContainerIdAsync(stack, container, ct).ConfigureAwait(false);
                        await WriteAsync(stack, container, "a", "one", ct).ConfigureAwait(false);
                        long first = await ObjectIdAsync(stack, containerId, "a", ct).ConfigureAwait(false);
                        Check.True(first > 0, "object ID assigned");
                        await WriteAsync(stack, container, "a", "two", ct).ConfigureAwait(false);
                        Check.Equal(first, await ObjectIdAsync(stack, containerId, "a", ct).ConfigureAwait(false), "overwrite keeps the object ID");
                        await WriteAsync(stack, container, "b", "three", ct).ConfigureAwait(false);
                        long other = await ObjectIdAsync(stack, containerId, "b", ct).ConfigureAwait(false);
                        Check.True(other > 0 && other != first, "another key has another object ID");
                        Check.True(await stack.Deletes.DeleteAsync(container, "a", ct).ConfigureAwait(false), "deleted");
                        await WriteAsync(stack, container, "a", "four", ct).ConfigureAwait(false);
                        long recreated = await ObjectIdAsync(stack, containerId, "a", ct).ConfigureAwait(false);
                        Check.True(recreated != first && recreated != other, "a recreated key is a new object");
                    }),

                    DbTest.StackCase("UnifiedStorage", "VersionsShareObjectId", "Every version and delete marker of a key shares its object ID", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        await stack.Containers.SetVersioningAsync(container, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
                        string containerId = await ContainerIdAsync(stack, container, ct).ConfigureAwait(false);
                        await WriteAsync(stack, container, "v", "one", ct).ConfigureAwait(false);
                        await WriteAsync(stack, container, "v", "two", ct).ConfigureAwait(false);
                        Check.True(await stack.Deletes.DeleteAsync(container, "v", ct).ConfigureAwait(false), "delete marker placed");
                        await WriteAsync(stack, container, "w", "other", ct).ConfigureAwait(false);
                        ObjectVersionEnumerationResult page = await stack.Db.Extents.EnumerateVersionsAsync(containerId, new ObjectVersionEnumerationQuery(), ct).ConfigureAwait(false);
                        long v = 0;
                        long w = 0;
                        int count = 0;
                        foreach (ObjectVersion version in page.Versions)
                        {
                            Check.True(version.ObjectId > 0, "version " + version.VersionId + " has an object ID");
                            if (version.Key == "v")
                            {
                                count++;
                                if (v == 0) v = version.ObjectId;
                                Check.Equal(v, version.ObjectId, "versions of v share an object ID");
                            }
                            else
                            {
                                w = version.ObjectId;
                            }
                        }
                        Check.Equal(3, count, "two versions and a marker of v");
                        Check.True(w > 0 && w != v, "w is another object");
                    }),

                    DbTest.StackCase("UnifiedStorage", "ContainerFileSettings", "A container has a root object ID and keeps its piece size, name case, and default attributes", async (stack, ct) =>
                    {
                        string name = DbTest.NewContainerName();
                        ContainerCreateRequest request = new ContainerCreateRequest
                        {
                            Name = name,
                            PieceBytes = 2097152,
                            NameCase = NameCaseEnum.Insensitive,
                            DefaultUid = 1000,
                            DefaultGid = 100,
                            DefaultFileMode = 416,
                            DefaultDirectoryMode = 488
                        };
                        await stack.Containers.CreateAsync(request, ct).ConfigureAwait(false);
                        Container? row = await stack.Db.Containers.ReadByNameAsync(name, ct).ConfigureAwait(false);
                        Check.NotNull(row, "container stored");
                        Check.True(row!.RootObjectId > 0, "root object ID assigned");
                        Check.Equal(2097152, row.PieceBytes, "piece size");
                        Check.Equal(NameCaseEnum.Insensitive, row.NameCase, "name case");
                        Check.Equal(1000L, row.DefaultUid ?? -1, "default uid");
                        Check.Equal(100L, row.DefaultGid ?? -1, "default gid");
                        Check.Equal(416, row.DefaultFileMode ?? -1, "default file mode");
                        Check.Equal(488, row.DefaultDirectoryMode ?? -1, "default directory mode");

                        string plain = await NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        Container? other = await stack.Db.Containers.ReadByNameAsync(plain, ct).ConfigureAwait(false);
                        Check.Equal(stack.Settings.Files.PieceBytes, other!.PieceBytes, "piece size defaults to Files.PieceBytes");
                        Check.Equal(NameCaseEnum.Sensitive, other.NameCase, "name case defaults to sensitive");
                        Check.True(other.RootObjectId > 0 && other.RootObjectId != row.RootObjectId, "each container has its own root object ID");

                        await Check.ThrowsAsync<PepperXException>(
                            () => stack.Containers.CreateAsync(new ContainerCreateRequest { Name = DbTest.NewContainerName(), PieceBytes = 1000 }, ct),
                            "a piece size out of range is refused");
                        await Check.ThrowsAsync<PepperXException>(
                            () => stack.Containers.CreateAsync(new ContainerCreateRequest { Name = DbTest.NewContainerName(), DefaultFileMode = 70000 }, ct),
                            "a mode out of range is refused");
                    }),

                    DbTest.StackCase("UnifiedStorage", "FileAttributes", "New objects take the container's default attributes; attributes change in place, belong to the object, and survive overwrites (FP1.6)", async (stack, ct) =>
                    {
                        string name = DbTest.NewContainerName();
                        await stack.Containers.CreateAsync(new ContainerCreateRequest { Name = name, DefaultUid = 1000, DefaultGid = 100, DefaultFileMode = 384 }, ct).ConfigureAwait(false);
                        await WriteAsync(stack, name, "f", "hello", ct).ConfigureAwait(false);
                        ObjectMetadata first = (await stack.Reads.ReadMetadataAsync(name, "f", ct).ConfigureAwait(false))!;
                        Check.NotNull(first.FileAttributes, "a string has file attributes");
                        Check.Equal("0600", first.FileAttributes!.Mode, "the container's default mode");
                        Check.Equal(1000L, first.FileAttributes.Uid ?? -1, "the container's default owner");
                        Check.Equal(100L, first.FileAttributes.Gid ?? -1, "the container's default group");
                        Check.Equal("File", first.FileAttributes.Kind, "kind");
                        Check.True(first.FileAttributes.ObjectId > 0, "object ID");

                        DateTime mtime = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
                        ObjectWriteResponse changed = await stack.Writes.UpdateMetadataAsync(name, "f", new UpdateMetadataRequest
                        {
                            FileAttributes = new PepperX.Core.Models.FileAttributes { Mode = "0640", Gid = 2000, ModifiedUtc = mtime, DosAttributes = new List<string> { "ReadOnly", "Archive" } }
                        }, ct).ConfigureAwait(false);
                        ObjectMetadata after = (await stack.Reads.ReadMetadataAsync(name, "f", ct).ConfigureAwait(false))!;
                        Check.Equal("0640", after.FileAttributes!.Mode, "mode changed");
                        Check.Equal(2000L, after.FileAttributes.Gid ?? -1, "group changed");
                        Check.Equal(1000L, after.FileAttributes.Uid ?? -1, "owner kept");
                        Check.Equal(mtime, after.FileAttributes.ModifiedUtc ?? DateTime.MinValue, "modification time set");
                        Check.Equal(2, after.FileAttributes.DosAttributes!.Count, "Windows attributes");
                        Check.Equal(first.ExtentId, after.ExtentId, "nothing was rewritten");
                        Check.Equal(first.VersionId, after.VersionId, "same version");
                        Check.Equal(first.Etag ?? first.Md5, after.Etag ?? after.Md5, "same ETag");
                        Check.Equal("hello", await ReadAllAsync(stack, name, "f", ct).ConfigureAwait(false), "content unchanged");

                        await WriteAsync(stack, name, "f", "replaced", ct).ConfigureAwait(false);
                        ObjectMetadata overwritten = (await stack.Reads.ReadMetadataAsync(name, "f", ct).ConfigureAwait(false))!;
                        Check.Equal("0640", overwritten.FileAttributes!.Mode, "an overwrite keeps the object's mode");
                        Check.Equal(2000L, overwritten.FileAttributes.Gid ?? -1, "and its group");
                        Check.Equal(first.FileAttributes.ObjectId ?? 0, overwritten.FileAttributes.ObjectId ?? -1, "and its ID");

                        await Check.ThrowsAsync<ArgumentException>(() => stack.Writes.UpdateMetadataAsync(name, "f", new UpdateMetadataRequest { FileAttributes = new PepperX.Core.Models.FileAttributes { LinkCount = 3 } }, ct), "a read-only field is refused");
                        await Check.ThrowsAsync<ArgumentException>(() => stack.Writes.UpdateMetadataAsync(name, "f", new UpdateMetadataRequest { FileAttributes = new PepperX.Core.Models.FileAttributes { Mode = "9999" } }, ct), "a mode that is not octal is refused");
                        await Check.ThrowsAsync<ArgumentException>(() => stack.Writes.UpdateMetadataAsync(name, "f", new UpdateMetadataRequest { FileAttributes = new PepperX.Core.Models.FileAttributes { Mode = "0644" } }, "null", ct), "attributes are not per version");

                        string plain = await NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        await WriteAsync(stack, plain, "g", "x", ct).ConfigureAwait(false);
                        ObjectMetadata defaults = (await stack.Reads.ReadMetadataAsync(plain, "g", ct).ConfigureAwait(false))!;
                        Check.Equal("0644", defaults.FileAttributes!.Mode, "Files.DefaultFileMode without container defaults");
                    }),

                    DbTest.StackCase("UnifiedStorage", "FastPath", "Whole-object writes keep one extent and no pieces (FP1.2)", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string containerId = await ContainerIdAsync(stack, container, ct).ConfigureAwait(false);
                        await WriteAsync(stack, container, "rest", "payload", ct).ConfigureAwait(false);
                        await RequireFastPathAsync(stack, containerId, "rest", ct).ConfigureAwait(false);

                        await stack.Writes.UpdateMetadataAsync(container, "rest", new UpdateMetadataRequest { Labels = new List<string> { "x" } }, ct).ConfigureAwait(false);
                        await RequireFastPathAsync(stack, containerId, "rest", ct).ConfigureAwait(false);

                        MultipartUpload upload = await stack.Multipart.InitiateAsync(container, "multi", "text/plain", null, ct).ConfigureAwait(false);
                        MultipartPart part = await stack.Multipart.UploadPartAsync(container, upload.Id, 1, new MemoryStream(Encoding.UTF8.GetBytes("multipart")), ct).ConfigureAwait(false);
                        CompleteMultipartUploadRequest complete = new CompleteMultipartUploadRequest();
                        complete.Parts.Add(new CompletedPart(1, part.Md5));
                        await stack.Multipart.CompleteAsync(container, upload.Id, complete, ct).ConfigureAwait(false);
                        // FP2.6: where parts are data extents (Durable), completion makes them the object's pieces instead of
                        // copying them into one extent; elsewhere the object is assembled into one extent.
                        if (stack.Db.MultipartUploads.StoresPartExtents)
                        {
                            Extent? multi = await stack.Db.Extents.ReadActiveAsync(containerId, "multi", ct).ConfigureAwait(false);
                            Check.Equal(ContentFormEnum.Pieces, multi!.ContentForm, "multi is its parts' pieces");
                            Check.Equal(part.ExtentId, (await stack.Db.Extents.ReadPiecesAsync(multi.Id, ct).ConfigureAwait(false)).Single().ExtentId, "the part's extent, not a copy");
                        }
                        else
                        {
                            await RequireFastPathAsync(stack, containerId, "multi", ct).ConfigureAwait(false);
                        }
                    }),

                    DbTest.StackCase("UnifiedStorage", "RangeWrites", "Range writes make a piece list, holes read as zeros, and ranges read back (FP1.3)", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string containerId = await ContainerIdAsync(stack, container, ct).ConfigureAwait(false);
                        ContentCommitResult first = await WriteRangeAsync(stack, container, "f", 0, "hello", null, ct).ConfigureAwait(false);
                        Check.Equal(ContentFormEnum.Pieces, first.ContentForm, "a range write commits a piece list");
                        Check.Equal("hello", await ReadAllAsync(stack, container, "f", ct).ConfigureAwait(false), "first range");

                        ContentCommitResult second = await WriteRangeAsync(stack, container, "f", 10, "world", null, ct).ConfigureAwait(false);
                        Check.Equal(first.ObjectId, second.ObjectId, "same object");
                        Check.Equal(15L, second.SizeBytes, "size grows to the end of the write");
                        Check.Equal(2, second.PieceCount, "two pieces and a hole");
                        Check.Equal("hello\0\0\0\0\0world", await ReadAllAsync(stack, container, "f", ct).ConfigureAwait(false), "the hole reads as zeros");
                        Check.Equal("lo\0\0\0\0\0wo", await ReadRangeAsync(stack, container, "f", 3, 9, ct).ConfigureAwait(false), "a range across pieces and the hole");

                        ContentCommitResult third = await WriteRangeAsync(stack, container, "f", 3, "LOW", null, ct).ConfigureAwait(false);
                        Check.Equal("helLOW\0\0\0\0world", await ReadAllAsync(stack, container, "f", ct).ConfigureAwait(false), "an overwrite inside and across a piece");
                        Check.True(third.ChangeCounter > second.ChangeCounter, "the change counter moves");
                        Extent current = (await stack.Db.Extents.ReadActiveAsync(containerId, "f", ct).ConfigureAwait(false))!;
                        Check.Equal(ContentEtag.For(current.ObjectId, current.Version), current.Etag ?? String.Empty, "a piece list's entity tag is its object ID and change counter");
                    }),

                    DbTest.StackCase("UnifiedStorage", "RangeOverExtent", "A range write over a whole-object write references the extent instead of copying it", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string containerId = await ContainerIdAsync(stack, container, ct).ConfigureAwait(false);
                        await WriteAsync(stack, container, "o", "abcdefghij", ct).ConfigureAwait(false);
                        Extent before = (await stack.Db.Extents.ReadActiveAsync(containerId, "o", ct).ConfigureAwait(false))!;
                        ContentCommitResult result = await WriteRangeAsync(stack, container, "o", 2, "XY", null, ct).ConfigureAwait(false);
                        Check.Equal(before.ObjectId, result.ObjectId, "same object");
                        Check.Equal(3, result.PieceCount, "head and tail of the extent around the new piece");
                        Check.Equal("abXYefghij", await ReadAllAsync(stack, container, "o", ct).ConfigureAwait(false), "content");
                        Extent after = (await stack.Db.Extents.ReadActiveAsync(containerId, "o", ct).ConfigureAwait(false))!;
                        List<ContentPiece> pieces = await stack.Db.Extents.ReadPiecesAsync(after.Id, ct).ConfigureAwait(false);
                        if (stack.Target == TestTargetEnum.Durable)
                        {
                            Check.Equal(before.Id, pieces[0].ExtentId, "the head names the earlier extent");
                            Check.Equal(before.Id, pieces[2].ExtentId, "the tail names the earlier extent");
                        }
                    }),

                    DbTest.StackCase("UnifiedStorage", "InlineAndResize", "Small content is stored inline when asked, grows into pieces, and resizes", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        ContentCommitOptions inline = new ContentCommitOptions { AllowInline = true };
                        ContentCommitResult small = await stack.Writes.WriteContentAsync(container, "s", new MemoryStream(Encoding.UTF8.GetBytes("tiny")), inline, ct).ConfigureAwait(false);
                        Check.Equal(ContentFormEnum.Inline, small.ContentForm, "inline when it fits and the caller asks");
                        Check.Equal("tiny", await ReadAllAsync(stack, container, "s", ct).ConfigureAwait(false), "inline content");
                        ContentCommitResult notInline = await stack.Writes.WriteContentAsync(container, "p", new MemoryStream(Encoding.UTF8.GetBytes("tiny")), null, ct).ConfigureAwait(false);
                        Check.Equal(ContentFormEnum.Pieces, notInline.ContentForm, "not inline unless asked");

                        string big = new string('z', (int)stack.Settings.Files.InlineMaxBytes + 10);
                        ContentCommitResult grown = await stack.Writes.WriteRangeAsync(container, "s", 4, new MemoryStream(Encoding.UTF8.GetBytes(big)), inline, ct).ConfigureAwait(false);
                        Check.Equal(ContentFormEnum.Pieces, grown.ContentForm, "past Files.InlineMaxBytes it becomes a piece list");
                        Check.Equal("tiny" + big, await ReadAllAsync(stack, container, "s", ct).ConfigureAwait(false), "inline bytes kept in a piece");

                        ContentCommitResult cut = await stack.Writes.SetSizeAsync(container, "s", 6, null, ct).ConfigureAwait(false);
                        Check.Equal(6L, cut.SizeBytes, "truncated");
                        Check.Equal("tinyzz", await ReadAllAsync(stack, container, "s", ct).ConfigureAwait(false), "truncated content");
                        await stack.Writes.SetSizeAsync(container, "s", 9, null, ct).ConfigureAwait(false);
                        Check.Equal("tinyzz\0\0\0", await ReadAllAsync(stack, container, "s", ct).ConfigureAwait(false), "extended with a hole");
                    }),

                    DbTest.StackCase("UnifiedStorage", "VersionedRanges", "In a versioned container each content commit is a version and older versions still read", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        await stack.Containers.SetVersioningAsync(container, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
                        await WriteAsync(stack, container, "v", "0123456789", ct).ConfigureAwait(false);
                        ObjectMetadata? original = await stack.Reads.ReadMetadataAsync(container, "v", ct).ConfigureAwait(false);
                        await WriteRangeAsync(stack, container, "v", 0, "AB", null, ct).ConfigureAwait(false);
                        Check.Equal("AB23456789", await ReadAllAsync(stack, container, "v", ct).ConfigureAwait(false), "current");
                        await using (ObjectReadHandle? old = await stack.Reads.ReadVersionAsync(container, "v", original!.VersionId, null, null, ct).ConfigureAwait(false))
                        {
                            Check.NotNull(old, "the earlier version");
                            Check.Equal("0123456789", await DrainAsync(old!.Payload, ct).ConfigureAwait(false), "the earlier version reads its own bytes");
                        }
                    })
                });
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Create a container with a generated name.
        /// </summary>
        /// <param name="stack">Service stack.</param>
        /// <param name="request">Request to start from, or null.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The container name.</returns>
        internal static async Task<string> NewContainerAsync(ServiceStack stack, ContainerCreateRequest? request, CancellationToken ct)
        {
            ContainerCreateRequest create = request ?? new ContainerCreateRequest();
            create.Name = DbTest.NewContainerName();
            await stack.Containers.CreateAsync(create, ct).ConfigureAwait(false);
            return create.Name;
        }

        /// <summary>
        /// The identifier of a container.
        /// </summary>
        /// <param name="stack">Service stack.</param>
        /// <param name="name">Container name.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Identifier.</returns>
        internal static async Task<string> ContainerIdAsync(ServiceStack stack, string name, CancellationToken ct)
        {
            Container? row = await stack.Db.Containers.ReadByNameAsync(name, ct).ConfigureAwait(false);
            if (row == null) throw new InvalidOperationException("container " + name + " missing");
            return row.Id;
        }

        /// <summary>
        /// The object ID of a key's current version.
        /// </summary>
        /// <param name="stack">Service stack.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Object ID.</returns>
        internal static async Task<long> ObjectIdAsync(ServiceStack stack, string containerId, string key, CancellationToken ct)
        {
            Extent? extent = await stack.Db.Extents.ReadActiveAsync(containerId, key, ct).ConfigureAwait(false);
            if (extent == null) throw new InvalidOperationException("key " + key + " missing");
            return extent.ObjectId;
        }

        /// <summary>
        /// Write a whole object with text content.
        /// </summary>
        /// <param name="stack">Service stack.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="payload">Text.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The write response.</returns>
        internal static Task<ObjectWriteResponse> WriteAsync(ServiceStack stack, string container, string key, string payload, CancellationToken ct)
        {
            MemoryStream ms = new MemoryStream(Encoding.UTF8.GetBytes(payload));
            return stack.Writes.WriteAsync(container, key, ms, "text/plain", null, null, null, false, ct);
        }

        /// <summary>
        /// Require a key's current version to be the single-extent fast path.
        /// </summary>
        /// <param name="stack">Service stack.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task RequireFastPathAsync(ServiceStack stack, string containerId, string key, CancellationToken ct)
        {
            Extent? extent = await stack.Db.Extents.ReadActiveAsync(containerId, key, ct).ConfigureAwait(false);
            Check.NotNull(extent, key + " exists");
            Check.Equal(ContentFormEnum.Extent, extent!.ContentForm, key + " is one extent");
            Check.True(extent.InlineContent == null, key + " has no inline bytes");
            Check.True(!String.IsNullOrEmpty(extent.StorageLocation), key + " has a file");
            List<ContentPiece> pieces = await stack.Db.Extents.ReadPiecesAsync(extent.Id, ct).ConfigureAwait(false);
            Check.Equal(0, pieces.Count, key + " has no piece rows");
        }

        /// <summary>
        /// Write text at an offset.
        /// </summary>
        /// <param name="stack">Service stack.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="offset">Offset.</param>
        /// <param name="text">Text.</param>
        /// <param name="options">Options, or null.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal static Task<ContentCommitResult> WriteRangeAsync(ServiceStack stack, string container, string key, long offset, string text, ContentCommitOptions? options, CancellationToken ct)
        {
            return stack.Writes.WriteRangeAsync(container, key, offset, new MemoryStream(Encoding.UTF8.GetBytes(text)), options, ct);
        }

        /// <summary>
        /// Read a whole object as text.
        /// </summary>
        /// <param name="stack">Service stack.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Text.</returns>
        internal static Task<string> ReadAllAsync(ServiceStack stack, string container, string key, CancellationToken ct)
        {
            return ReadRangeAsync(stack, container, key, null, null, ct);
        }

        /// <summary>
        /// Read a range of an object as text.
        /// </summary>
        /// <param name="stack">Service stack.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="offset">Offset, or null.</param>
        /// <param name="count">Count, or null.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Text.</returns>
        internal static async Task<string> ReadRangeAsync(ServiceStack stack, string container, string key, long? offset, long? count, CancellationToken ct)
        {
            await using (ObjectReadHandle? handle = await stack.Reads.ReadAsync(container, key, offset, count, ct).ConfigureAwait(false))
            {
                if (handle == null) throw new InvalidOperationException("key " + key + " missing");
                return await DrainAsync(handle.Payload, ct).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read a stream to its end as text.
        /// </summary>
        /// <param name="payload">Stream.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Text.</returns>
        internal static async Task<string> DrainAsync(Stream payload, CancellationToken ct)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                await payload.CopyToAsync(ms, ct).ConfigureAwait(false);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        #endregion
    }
}
