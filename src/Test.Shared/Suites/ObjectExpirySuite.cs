namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Storage;
    using Touchstone.Core;

    /// <summary>
    /// Object expiry semantics at the service layer: setting expiry on write, the container default, the
    /// Redis-style conditions, and above all that an expired object is invisible everywhere the moment it
    /// expires, before the sweeper has removed it.
    /// </summary>
    public static class ObjectExpirySuite
    {
        private const string SuiteId = "ObjectExpiry";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Object expiry",
                cases: new List<TestCaseDescriptor>
                {
                    ExpiryTestHelper.IsolatedCase(SuiteId, "WriteWithTtl", "A write with a TTL records the expiry on the response and metadata", async (driver, stack, ct) =>
                    {
                        string c = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                        DateTime expected = DateTime.UtcNow.AddSeconds(3600);
                        ObjectWriteResponse write = await ExpiryTestHelper.WriteAsync(stack, c, "k", "v", ObjectExpiry.FromTtlSeconds(3600), ct);
                        Check.True(ExpiryTestHelper.Near(expected, write.ExpiresUtc, 5), "write response carries the expiry");

                        ObjectMetadata? meta = await stack.Reads.ReadMetadataAsync(c, "k", ct);
                        Check.True(ExpiryTestHelper.Near(expected, meta!.ExpiresUtc, 5), "metadata carries the expiry");

                        await using (ObjectReadHandle? handle = await stack.Reads.ReadAsync(c, "k", null, null, ct))
                        {
                            Check.True(ExpiryTestHelper.Near(expected, handle!.Extent.ExpiresUtc, 5), "read handle carries the expiry");
                        }

                        ObjectWriteResponse never = await ExpiryTestHelper.WriteAsync(stack, c, "n", "v", null, ct);
                        Check.True(never.ExpiresUtc == null, "a write without an expiry never expires");

                        EnumerationResult<ObjectMetadata> listed = await stack.Search.EnumerateContainerAsync(c, new EnumerationQuery { Prefix = "k" }, ct);
                        Check.True(ExpiryTestHelper.Near(expected, listed.Objects[0].ExpiresUtc, 5), "enumeration results carry the expiry");
                        EnumerationResult<ObjectMetadata> searched = await stack.Search.SearchAllAsync(new EnumerationQuery { Containers = new List<string> { c }, Prefix = "k" }, ct);
                        Check.True(ExpiryTestHelper.Near(expected, searched.Objects[0].ExpiresUtc, 5), "search results carry the expiry");
                    }),

                    ExpiryTestHelper.IsolatedCase(SuiteId, "ExpiredInvisibleBeforeSweep", "An expired object is invisible to read, head, exists, list, search, and counts before it is swept", async (driver, stack, ct) =>
                    {
                        string c = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                        await ExpiryTestHelper.WriteAsync(stack, c, "live", "aaa", null, ct);
                        await ExpiryTestHelper.WriteAsync(stack, c, "gone", "bbb", ObjectExpiry.FromTtlSeconds(3600), ct);
                        Container container = await stack.Containers.RequireAsync(c, ct);
                        Extent? before = await driver.Extents.ReadActiveAsync(container.Id, "gone", ct);
                        Check.NotNull(before, "object live before expiry");

                        await ExpiryTestHelper.ExpireNowAsync(stack, c, "gone", ct);

                        Check.True(await stack.Reads.ReadAsync(c, "gone", null, null, ct) == null, "read returns nothing");
                        Check.True(await stack.Reads.ReadMetadataAsync(c, "gone", ct) == null, "head returns nothing");
                        Check.False(await stack.Reads.ExistsAsync(c, "gone", ct), "exists is false");

                        EnumerationResult<ObjectMetadata> list = await stack.Search.EnumerateContainerAsync(c, new EnumerationQuery(), ct);
                        Check.Equal(1, list.Objects.Count, "list shows only the live object");
                        Check.Equal("live", list.Objects[0].Key, "list shows the live key");

                        EnumerationResult<ObjectMetadata> search = await stack.Search.SearchAllAsync(new EnumerationQuery { Prefix = "gone" }, ct);
                        Check.Equal(0, search.Objects.Count, "search excludes the expired object");

                        Check.Equal(1L, await driver.Extents.CountActiveAsync(container.Id, ct), "live count excludes it");
                        Check.Equal(1L, await driver.Extents.CountExpiredAsync(container.Id, ct), "it is expired, not yet swept");
                        Check.NotNull(await driver.Extents.ReadByIdAsync(before!.Id, ct), "the row is still present (unswept)");
                    }),

                    ExpiryTestHelper.IsolatedCase(SuiteId, "ShortTtlLapses", "A short TTL lapses on its own without any further call", async (driver, stack, ct) =>
                    {
                        string c = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                        // "Visible before the TTL" is only meaningful when the write and the check fit inside the TTL;
                        // under load, retry with a fresh key until one does.
                        string key = String.Empty;
                        bool seenLive = false;
                        for (int attempt = 0; attempt < 10 && !seenLive; attempt++)
                        {
                            key = "k" + attempt;
                            Stopwatch window = Stopwatch.StartNew();
                            await ExpiryTestHelper.WriteAsync(stack, c, key, "v", ObjectExpiry.FromTtlSeconds(2), ct);
                            bool exists = await stack.Reads.ExistsAsync(c, key, ct);
                            if (window.Elapsed < TimeSpan.FromMilliseconds(1500))
                            {
                                Check.True(exists, "visible before the TTL");
                                seenLive = true;
                            }
                        }
                        Check.True(seenLive, "a write and read completed inside the TTL");

                        // Expiry is judged on the PostgreSQL clock: wait until it lapses, with no other call.
                        Check.True(await TestWait.UntilAsync(async () => !await stack.Reads.ExistsAsync(c, key, ct), ct), "invisible after the TTL");
                        Check.True(await stack.Reads.ReadMetadataAsync(c, key, ct) == null, "metadata gone after the TTL");
                    }),

                    ExpiryTestHelper.IsolatedCase(SuiteId, "ContainerDefaultTtl", "The container default TTL applies only to writes without their own expiry", async (driver, stack, ct) =>
                    {
                        string c = await ExpiryTestHelper.NewContainerAsync(stack, 120, ct);
                        ContainerResponse? read = await stack.Containers.ReadAsync(c, ct);
                        Check.Equal(120L, read!.DefaultTtlSeconds ?? -1, "container reports its default TTL");

                        ObjectWriteResponse byDefault = await ExpiryTestHelper.WriteAsync(stack, c, "d", "v", null, ct);
                        Check.True(ExpiryTestHelper.Near(DateTime.UtcNow.AddSeconds(120), byDefault.ExpiresUtc, 5), "default TTL applied");

                        ObjectWriteResponse explicitTtl = await ExpiryTestHelper.WriteAsync(stack, c, "e", "v", ObjectExpiry.FromTtlSeconds(30), ct);
                        Check.True(ExpiryTestHelper.Near(DateTime.UtcNow.AddSeconds(30), explicitTtl.ExpiresUtc, 5), "explicit TTL wins");

                        ObjectWriteResponse never = await ExpiryTestHelper.WriteAsync(stack, c, "n", "v", ObjectExpiry.Never, ct);
                        Check.True(never.ExpiresUtc == null, "no-expiry overrides the default");

                        ContainerResponse cleared = await stack.Containers.SetDefaultTtlAsync(c, null, ct);
                        Check.True(cleared.DefaultTtlSeconds == null, "default cleared");
                        ObjectWriteResponse after = await ExpiryTestHelper.WriteAsync(stack, c, "after", "v", null, ct);
                        Check.True(after.ExpiresUtc == null, "writes after clearing do not expire");
                        Check.True(ExpiryTestHelper.Near(DateTime.UtcNow.AddSeconds(120), (await stack.Reads.ReadMetadataAsync(c, "d", ct))!.ExpiresUtc, 10), "existing objects keep their expiry");

                        ContainerResponse clamped = await stack.Containers.SetDefaultTtlAsync(c, Container.MaxDefaultTtlSeconds * 10, ct);
                        Check.Equal(Container.MaxDefaultTtlSeconds, clamped.DefaultTtlSeconds ?? -1, "default TTL clamped");
                        ContainerResponse zero = await stack.Containers.SetDefaultTtlAsync(c, 0, ct);
                        Check.True(zero.DefaultTtlSeconds == null, "zero clears the default");
                    }),

                    ExpiryTestHelper.IsolatedCase(SuiteId, "InvalidExpiryRejected", "A past absolute expiry or conflicting options are rejected on write", async (driver, stack, ct) =>
                    {
                        string c = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                        await Check.ThrowsAsync<ArgumentException>(() => ExpiryTestHelper.WriteAsync(stack, c, "k", "v", ObjectExpiry.At(DateTime.UtcNow.AddMinutes(-1)), ct), "past absolute expiry");
                        Check.Throws<ArgumentException>(() => ObjectExpiry.FromRequest(10, DateTime.UtcNow.AddHours(1), false), "TTL and absolute together");
                        Check.Throws<ArgumentException>(() => ObjectExpiry.FromRequest(10, null, true), "TTL and no-expiry together");
                        Check.Throws<ArgumentException>(() => ObjectExpiry.FromRequest(0, null, false), "zero TTL");
                        Check.Throws<ArgumentException>(() => ObjectExpiry.FromRequest(-5, null, false), "negative TTL");
                        Check.False(await stack.Reads.ExistsAsync(c, "k", ct), "nothing written");
                    }),

                    ExpiryTestHelper.IsolatedCase(SuiteId, "ConditionsMatchRedis", "NX, XX, GT, and LT behave as in Redis, with no expiry treated as infinite", async (driver, stack, ct) =>
                    {
                        string c = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                        await ExpiryTestHelper.WriteAsync(stack, c, "k", "v", null, ct);
                        DateTime soon = DateTime.UtcNow.AddSeconds(100);
                        DateTime later = DateTime.UtcNow.AddSeconds(200);

                        Check.False((await stack.Expiry.SetExpiryAsync(c, "k", soon, ExpiryConditionEnum.IfHasExpiry, ct)).Applied, "XX on no expiry: not applied");
                        Check.False((await stack.Expiry.SetExpiryAsync(c, "k", soon, ExpiryConditionEnum.IfGreater, ct)).Applied, "GT on no expiry (infinite): not applied");
                        ExpiryUpdateResult lt = await stack.Expiry.SetExpiryAsync(c, "k", soon, ExpiryConditionEnum.IfLess, ct);
                        Check.True(lt.Applied, "LT on no expiry (infinite): applied");
                        Check.True(lt.PreviousExpiresUtc == null, "previous expiry was none");

                        Check.False((await stack.Expiry.SetExpiryAsync(c, "k", later, ExpiryConditionEnum.IfNoExpiry, ct)).Applied, "NX with an expiry: not applied");
                        Check.False((await stack.Expiry.SetExpiryAsync(c, "k", soon.AddSeconds(-50), ExpiryConditionEnum.IfGreater, ct)).Applied, "GT with an earlier time: not applied");
                        Check.True((await stack.Expiry.SetExpiryAsync(c, "k", later, ExpiryConditionEnum.IfGreater, ct)).Applied, "GT with a later time: applied");
                        Check.False((await stack.Expiry.SetExpiryAsync(c, "k", later.AddSeconds(50), ExpiryConditionEnum.IfLess, ct)).Applied, "LT with a later time: not applied");
                        Check.True((await stack.Expiry.SetExpiryAsync(c, "k", soon, ExpiryConditionEnum.IfHasExpiry, ct)).Applied, "XX with an expiry: applied");
                        Check.True(ExpiryTestHelper.Near(soon, (await stack.Reads.ReadMetadataAsync(c, "k", ct))!.ExpiresUtc, 2), "expiry is the last applied value");

                        ExpiryUpdateResult persist = await stack.Expiry.SetExpiryAsync(c, "k", null, ExpiryConditionEnum.IfHasExpiry, ct);
                        Check.True(persist.Applied, "clear (PERSIST) applied");
                        Check.True((await stack.Reads.ReadMetadataAsync(c, "k", ct))!.ExpiresUtc == null, "expiry cleared");
                        Check.False((await stack.Expiry.SetExpiryAsync(c, "k", null, ExpiryConditionEnum.IfHasExpiry, ct)).Applied, "second PERSIST not applied");

                        ExpiryUpdateResult missing = await stack.Expiry.SetExpiryAsync(c, "missing", soon, ExpiryConditionEnum.Always, ct);
                        Check.False(missing.Found, "missing key reported not found");
                        Check.False(missing.Applied, "missing key not applied");
                        await Check.ThrowsAsync<ObjectNotFoundException>(() => stack.Expiry.UpdateAsync(c, "missing", new UpdateExpiryRequest { TtlSeconds = 10 }, ct), "update on a missing key");
                        await Check.ThrowsAsync<ArgumentException>(() => stack.Expiry.UpdateAsync(c, "k", new UpdateExpiryRequest { TtlSeconds = 10, ExpiresUtc = DateTime.UtcNow.AddHours(1) }, ct), "both fields");
                    }),

                    ExpiryTestHelper.IsolatedCase(SuiteId, "KeepAndOverwrite", "Overwrite replaces the expiry unless it asks to keep it; metadata updates keep it", async (driver, stack, ct) =>
                    {
                        string c = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                        ObjectWriteResponse first = await ExpiryTestHelper.WriteAsync(stack, c, "k", "1", ObjectExpiry.FromTtlSeconds(600), ct);

                        ObjectWriteResponse kept = await ExpiryTestHelper.WriteAsync(stack, c, "k", "2", ObjectExpiry.Keep, ct);
                        Check.True(ExpiryTestHelper.Near(first.ExpiresUtc!.Value, kept.ExpiresUtc, 0.01), "Keep preserves the expiry across an overwrite");

                        await stack.Writes.UpdateMetadataAsync(c, "k", new UpdateMetadataRequest { Labels = new List<string> { "x" } }, ct);
                        Check.True(ExpiryTestHelper.Near(first.ExpiresUtc.Value, (await stack.Reads.ReadMetadataAsync(c, "k", ct))!.ExpiresUtc, 0.01), "metadata update preserves the expiry");

                        ObjectWriteResponse replaced = await ExpiryTestHelper.WriteAsync(stack, c, "k", "3", null, ct);
                        Check.True(replaced.ExpiresUtc == null, "a plain overwrite clears the expiry");

                        ObjectWriteResponse keptNone = await ExpiryTestHelper.WriteAsync(stack, c, "fresh", "1", ObjectExpiry.Keep, ct);
                        Check.True(keptNone.ExpiresUtc == null, "Keep on a new key means no expiry");
                    }),

                    ExpiryTestHelper.IsolatedCase(SuiteId, "ExpiredKeyIsFree", "An expired key can be written with no-overwrite and deleting it reports not found", async (driver, stack, ct) =>
                    {
                        string c = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                        await ExpiryTestHelper.WriteAsync(stack, c, "k", "old", ObjectExpiry.FromTtlSeconds(600), ct);
                        await ExpiryTestHelper.WriteAsync(stack, c, "d", "old", ObjectExpiry.FromTtlSeconds(600), ct);
                        await ExpiryTestHelper.ExpireNowAsync(stack, c, "k", ct);
                        await ExpiryTestHelper.ExpireNowAsync(stack, c, "d", ct);

                        await ExpiryTestHelper.WriteAsync(stack, c, "k", "new", null, ct, noOverwrite: true);
                        await using (ObjectReadHandle? handle = await stack.Reads.ReadAsync(c, "k", null, null, ct))
                        {
                            Check.NotNull(handle, "new object readable");
                            Check.True(handle!.Extent.ExpiresUtc == null, "new object has no expiry");
                        }

                        Check.False(await stack.Deletes.DeleteAsync(c, "d", ct), "deleting an expired key reports not found");

                        string onlyExpired = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                        await ExpiryTestHelper.WriteAsync(stack, onlyExpired, "x", "v", null, ct);
                        await ExpiryTestHelper.ExpireNowAsync(stack, onlyExpired, "x", ct);
                        await stack.Containers.DeleteAsync(onlyExpired, false, ct);
                        Check.False(await stack.Containers.ExistsAsync(onlyExpired, ct), "a container holding only expired objects deletes without force");
                        Check.True(await stack.Reads.ExistsAsync(c, "k", ct), "the other container is untouched");
                        Check.False((await stack.Expiry.SetExpiryAsync(c, "d", null, ExpiryConditionEnum.Always, ct)).Found, "an expired key cannot be revived by clearing its expiry");
                    }),

                    ExpiryTestHelper.IsolatedCase(SuiteId, "ExpiryChangeWritesSidecar", "Changing expiry after the write records it beside the extent for rehydration", async (driver, stack, ct) =>
                    {
                        string c = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                        await ExpiryTestHelper.WriteAsync(stack, c, "k", "v", null, ct);
                        Container container = await stack.Containers.RequireAsync(c, ct);
                        Extent? extent = await driver.Extents.ReadActiveAsync(container.Id, "k", ct);
                        Check.True(await stack.Storage.ReadExpiryRecordAsync(extent!.StorageLocation, ct) == null, "no sidecar before any change");

                        DateTime when = DateTime.UtcNow.AddHours(2);
                        await stack.Expiry.SetExpiryAsync(c, "k", when, ExpiryConditionEnum.Always, ct);
                        ExtentExpiryRecord? record = await stack.Storage.ReadExpiryRecordAsync(extent.StorageLocation, ct);
                        Check.NotNull(record, "sidecar written");
                        Check.Equal(extent.Id, record!.ExtentId, "sidecar names the extent");
                        Check.True(ExpiryTestHelper.Near(when, record.ExpiresUtc, 0.01), "sidecar holds the new expiry");

                        await stack.Expiry.SetExpiryAsync(c, "k", null, ExpiryConditionEnum.Always, ct);
                        record = await stack.Storage.ReadExpiryRecordAsync(extent.StorageLocation, ct);
                        Check.True(record != null && record.ExpiresUtc == null, "sidecar records the cleared expiry");

                        await stack.Deletes.DeleteAsync(c, "k", ct);
                        Check.True(await stack.Storage.ReadExpiryRecordAsync(extent.StorageLocation, ct) == null, "sidecar removed with the extent");
                    })
                });
        }
    }
}
