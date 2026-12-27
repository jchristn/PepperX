namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using Touchstone.Core;
    using FileAttributes = PepperX.Core.Models.FileAttributes;

    /// <summary>
    /// archive/FILE_PROTOCOLS_PLAN.md FP1.9: the follow-ups to the unified storage model. File attributes named by a write are
    /// committed with it; copies, multipart completions, clones, and restores carry them; backups include every content
    /// form; repair never brings back a deleted version. Runs on the Durable target and, retargeted, on Memory.
    /// </summary>
    public static class UnifiedStorageFollowUpSuite
    {
        #region Private-Members

        private const string SuiteId = "UnifiedStorageFollowUp";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Unified storage model follow-ups (FP1.9)",
                cases: new List<TestCaseDescriptor>
                {
                    DbTest.StackCase(SuiteId, "WriteAttributesOneCommit", "File attributes named by a whole-object write are committed with it: one change, never the defaults first", async (stack, ct) =>
                    {
                        string name = DbTest.NewContainerName();
                        await stack.Containers.CreateAsync(new ContainerCreateRequest { Name = name, DefaultUid = 1000, DefaultGid = 100, DefaultFileMode = 384 }, ct).ConfigureAwait(false);
                        string containerId = await UnifiedStorageSuite.ContainerIdAsync(stack, name, ct).ConfigureAwait(false);

                        // A change counter is per key in Durable mode and one counter for the store in Memory mode, so "one
                        // change" is measured against a plain write and a plain overwrite made just before.
                        bool shared = stack.Target == TestTargetEnum.Memory;
                        await stack.Writes.WriteAsync(name, "plain", new MemoryStream(Encoding.UTF8.GetBytes("x")), null, null, null, null, false, ct).ConfigureAwait(false);
                        Extent plain = (await stack.Db.Extents.ReadActiveAsync(containerId, "plain", ct).ConfigureAwait(false))!;
                        await stack.Writes.WriteAsync(name, "plain", new MemoryStream(Encoding.UTF8.GetBytes("x2")), null, null, null, null, false, ct).ConfigureAwait(false);
                        long overwriteStep = (await stack.Db.Extents.ReadActiveAsync(containerId, "plain", ct).ConfigureAwait(false))!.Version - plain.Version;
                        long lastVersion = plain.Version + overwriteStep;

                        DateTime mtime = new DateTime(2025, 5, 6, 7, 8, 9, DateTimeKind.Utc);
                        FileAttributes named = new FileAttributes { Mode = "0750", Uid = 42, ModifiedUtc = mtime };
                        await stack.Writes.WriteAsync(name, "named", new MemoryStream(Encoding.UTF8.GetBytes("y")), null, null, null, null, false, ct, fileAttributes: named).ConfigureAwait(false);
                        Extent created = (await stack.Db.Extents.ReadActiveAsync(containerId, "named", ct).ConfigureAwait(false))!;
                        Check.Equal(shared ? lastVersion + 1 : plain.Version, created.Version, "a new object with named attributes is one change, like a plain write");
                        Check.Equal(488, created.Posix!.Mode, "mode as named");
                        Check.Equal(42L, created.Posix.Uid, "owner as named");
                        Check.Equal(100L, created.Posix.Gid, "group from the container's defaults");
                        Check.Equal(mtime, created.Posix.ModifiedUtc ?? DateTime.MinValue, "modification time as named");
                        Check.Equal(ContentFormEnum.Extent, created.ContentForm, "still the single-extent fast path");

                        await stack.Writes.UpdateMetadataAsync(name, "named", new UpdateMetadataRequest { FileAttributes = new FileAttributes { Gid = 7 } }, ct).ConfigureAwait(false);
                        Extent before = (await stack.Db.Extents.ReadActiveAsync(containerId, "named", ct).ConfigureAwait(false))!;
                        await stack.Writes.WriteAsync(name, "named", new MemoryStream(Encoding.UTF8.GetBytes("z")), null, null, null, null, false, ct, fileAttributes: new FileAttributes { Uid = 43 }).ConfigureAwait(false);
                        Extent overwritten = (await stack.Db.Extents.ReadActiveAsync(containerId, "named", ct).ConfigureAwait(false))!;
                        Check.Equal(before.Version + overwriteStep, overwritten.Version, "an overwrite with named attributes is one change, like a plain overwrite");
                        Check.Equal(43L, overwritten.Posix!.Uid, "owner as named");
                        Check.Equal(7L, overwritten.Posix.Gid, "group kept from the previous version");
                        Check.Equal(488, overwritten.Posix.Mode, "mode kept from the previous version");
                        Check.Equal(created.ObjectId, overwritten.ObjectId, "same object");

                        await stack.Writes.UpdateMetadataAsync(name, "named", new UpdateMetadataRequest { Labels = new List<string> { "l" }, FileAttributes = new FileAttributes { Mode = "0600" } }, ct).ConfigureAwait(false);
                        Extent relabeled = (await stack.Db.Extents.ReadActiveAsync(containerId, "named", ct).ConfigureAwait(false))!;
                        Check.Equal(overwritten.Version + overwriteStep, relabeled.Version, "labels and attributes together are one change, like a plain overwrite");
                        Check.Equal(384, relabeled.Posix!.Mode, "mode changed with the labels");
                        Check.Equal(43L, relabeled.Posix.Uid, "owner kept");

                        await Check.ThrowsAsync<ArgumentException>(() => stack.Writes.WriteAsync(name, "bad", new MemoryStream(new byte[1]), null, null, null, null, false, ct, fileAttributes: new FileAttributes { Uid = -1 }), "an owner out of range is refused");
                        Check.True(await stack.Db.Extents.ReadActiveAsync(containerId, "bad", ct).ConfigureAwait(false) == null, "and nothing is written");
                    })
                });
        }

        #endregion
    }
}
