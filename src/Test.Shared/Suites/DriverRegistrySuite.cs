namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Format;
    using Touchstone.Core;

    /// <summary>
    /// ST1: the storage driver registry. New extents go to the write driver, and an extent is served by the driver its row names.
    /// </summary>
    public static class DriverRegistrySuite
    {
        private const string _Suite = "DriverRegistry";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(_Suite, "Storage driver registry (ST1)", new List<TestCaseDescriptor>
            {
                Case("Dispatch", "Extents of two drivers side by side are each served by their own", async (disk, memory, ct) =>
                {
                    ExtentStorageDriverRegistry registry = new ExtentStorageDriverRegistry(disk, memory);
                    Extent first = await WriteAsync(registry, "written by the registry", ct).ConfigureAwait(false);
                    Extent second = await WriteAsync(memory, "written by the other driver", ct).ConfigureAwait(false);
                    Check.Equal(StorageDriverTypeEnum.Disk, first.StorageDriver, "the registry writes with the write driver");
                    Check.Equal("written by the registry", await ReadAsync(registry, first, ct).ConfigureAwait(false), "first");
                    Check.Equal("written by the other driver", await ReadAsync(registry, second, ct).ConfigureAwait(false), "second");
                    Check.False(await registry.ExistsAsync(second.StorageLocation, ct).ConfigureAwait(false), "the write driver does not have the other driver's extent");
                }),
                Case("Reclaimer", "The reclaimer knows the owner of a file by the driver's own locations", async (disk, memory, ct) =>
                {
                    using (ServiceStack stack = await ServiceStack.CreateMemoryAsync(null, null, ct).ConfigureAwait(false))
                    {
                        ExtentReclaimer reclaimer = new ExtentReclaimer(stack.Db, new ExtentStorageDriverRegistry(disk, memory));
                        Extent hash = await WriteAsync(memory, "snapshot", ct).ConfigureAwait(false);
                        hash.ValueType = ValueTypeEnum.Hash;
                        Check.True(reclaimer.OwnsFile(hash), "a live value owns the snapshot named after itself");
                        hash.Id = "ext_other";
                        Check.False(reclaimer.OwnsFile(hash), "and no other");
                    }
                }),
                Case("Unknown", "An extent of a driver that is not there is refused with the reason", async (disk, memory, ct) =>
                {
                    ExtentStorageDriverRegistry registry = new ExtentStorageDriverRegistry(memory);
                    Extent extent = await WriteAsync(disk, "x", ct).ConfigureAwait(false);
                    try
                    {
                        registry.For(extent);
                        throw new InvalidOperationException("expected a refusal");
                    }
                    catch (NotSupportedException e)
                    {
                        Check.True(e.Message.Contains("Disk") && e.Message.Contains("Memory"), "names both: " + e.Message);
                    }
                    Check.Throws<ArgumentException>(() => new ExtentStorageDriverRegistry(memory, memory), "two of one type");
                })
            });
        }

        private static async Task<Extent> WriteAsync(IExtentStorageDriver driver, string text, CancellationToken ct)
        {
            ExtentHeader header = StorageTestHelper.NewHeader("ctr_registry", "registry", "k");
            ExtentWriteResult result = await StorageTestHelper.WriteBytesAsync(driver, header, Encoding.UTF8.GetBytes(text), ct).ConfigureAwait(false);
            return new Extent { Id = header.ExtentId, ContainerId = header.ContainerId, Key = header.Key, StorageDriver = driver.Type, StorageLocation = result.Location };
        }

        private static async Task<string> ReadAsync(IExtentStorageDriver storage, Extent extent, CancellationToken ct)
        {
            return Encoding.UTF8.GetString(await StorageTestHelper.ReadAllAsync(storage.For(extent), extent.StorageLocation, true, ct).ConfigureAwait(false));
        }

        private static TestCaseDescriptor Case(string id, string name, Func<IExtentStorageDriver, IExtentStorageDriver, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(_Suite, id, name, async ct =>
            {
                string root = StorageTestHelper.NewRoot();
                try
                {
                    IExtentStorageDriver disk = await TestTarget.NewStorageAsync(TestTargetEnum.Durable, root, ct).ConfigureAwait(false);
                    IExtentStorageDriver memory = await TestTarget.NewStorageAsync(TestTargetEnum.Memory, root, ct).ConfigureAwait(false);
                    await body(disk, memory, ct).ConfigureAwait(false);
                }
                finally
                {
                    StorageTestHelper.Cleanup(root);
                }
            });
        }
    }
}
