namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using Touchstone.Core;

    /// <summary>
    /// The unified storage model (FILE_PROTOCOLS_PLAN.md FP1): object identity, container file settings, POSIX attributes,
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

        #endregion
    }
}
