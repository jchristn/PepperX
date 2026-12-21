namespace PepperX.Core.Storage
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Storage.Format;

    /// <summary>
    /// Every storage driver this controller has, by type. Calls made on the registry itself go to the write driver, the one that new
    /// extents are stored with. A caller that has an extent row uses <see cref="Resolve(StorageDriverTypeEnum)"/>, usually through
    /// <see cref="ExtentStorageDriverExtensions.For(IExtentStorageDriver, Extent)"/>, so that the extent is served by the driver that wrote it.
    /// Thread-safe: the set of drivers is fixed at construction.
    /// </summary>
    public sealed class ExtentStorageDriverRegistry : IExtentStorageDriver, IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// The driver that new extents are written with.
        /// </summary>
        public IExtentStorageDriver Write
        {
            get
            {
                return _Write;
            }
        }

        /// <summary>
        /// Every driver, the write driver first.
        /// </summary>
        public IReadOnlyList<IExtentStorageDriver> Drivers
        {
            get
            {
                return _Drivers;
            }
        }

        /// <inheritdoc />
        public StorageDriverTypeEnum Type => _Write.Type;

        /// <inheritdoc />
        public string Name => _Write.Name;

        #endregion

        #region Private-Members

        private readonly IExtentStorageDriver _Write;
        private readonly List<IExtentStorageDriver> _Drivers = new List<IExtentStorageDriver>();
        private readonly Dictionary<StorageDriverTypeEnum, IExtentStorageDriver> _ByType = new Dictionary<StorageDriverTypeEnum, IExtentStorageDriver>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the registry.
        /// </summary>
        /// <param name="write">The driver that new extents are written with.</param>
        /// <param name="others">Drivers that only serve the extents they already hold.</param>
        /// <exception cref="ArgumentNullException"><paramref name="write"/> or one of <paramref name="others"/> is null.</exception>
        /// <exception cref="ArgumentException">Two drivers have the same type.</exception>
        public ExtentStorageDriverRegistry(IExtentStorageDriver write, params IExtentStorageDriver[] others)
        {
            _Write = write ?? throw new ArgumentNullException(nameof(write));
            Add(write);
            if (others == null) return;
            foreach (IExtentStorageDriver driver in others) Add(driver ?? throw new ArgumentNullException(nameof(others)));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The driver of a type.
        /// </summary>
        /// <param name="type">Driver type, as recorded on an extent.</param>
        /// <returns>Driver.</returns>
        /// <exception cref="NotSupportedException">This controller has no driver of that type.</exception>
        public IExtentStorageDriver Resolve(StorageDriverTypeEnum type)
        {
            if (_ByType.TryGetValue(type, out IExtentStorageDriver? driver)) return driver;
            throw new NotSupportedException("An extent is stored with the " + type + " storage driver, which this controller does not have. It has: " + String.Join(", ", _ByType.Keys) + ".");
        }

        /// <inheritdoc />
        public async Task InitializeAsync(CancellationToken token = default)
        {
            foreach (IExtentStorageDriver driver in _Drivers) await driver.InitializeAsync(token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<ExtentWriteResult> WriteAsync(ExtentHeader header, System.IO.Stream payload, CancellationToken token = default) => _Write.WriteAsync(header, payload, token);

        /// <inheritdoc />
        public Task<ExtentWriteResult> WriteAsync(ExtentHeader header, System.IO.Stream payload, bool deferFlush, CancellationToken token = default) => _Write.WriteAsync(header, payload, deferFlush, token);

        /// <inheritdoc />
        public Task FlushAsync(IReadOnlyList<string> locations, CancellationToken token = default) => _Write.FlushAsync(locations, token);

        /// <inheritdoc />
        public Task<ExtentHeader> ReadHeaderAsync(string location, CancellationToken token = default) => _Write.ReadHeaderAsync(location, token);

        /// <inheritdoc />
        public Task<ExtentPayloadStream> OpenReadAsync(string location, bool verifyChecksum, CancellationToken token = default) => _Write.OpenReadAsync(location, verifyChecksum, token);

        /// <inheritdoc />
        public Task<ExtentPayloadStream> OpenReadRangeAsync(string location, long offset, long count, CancellationToken token = default) => _Write.OpenReadRangeAsync(location, offset, count, token);

        /// <inheritdoc />
        public Task<StorageRebuildResult> RebuildAsync(bool mutate, CancellationToken token = default) => _Write.RebuildAsync(mutate, token);

        /// <inheritdoc />
        public bool DeletesWithRow => _Write.DeletesWithRow;

        /// <inheritdoc />
        public void ExtentsDeleted()
        {
            foreach (IExtentStorageDriver driver in _Drivers) driver.ExtentsDeleted();
        }

        /// <inheritdoc />
        public Task<bool> DeleteAsync(string location, CancellationToken token = default) => _Write.DeleteAsync(location, token);

        /// <inheritdoc />
        public Task WriteExpiryRecordAsync(string location, ExtentExpiryRecord record, CancellationToken token = default) => _Write.WriteExpiryRecordAsync(location, record, token);

        /// <inheritdoc />
        public Task<ExtentExpiryRecord?> ReadExpiryRecordAsync(string location, CancellationToken token = default) => _Write.ReadExpiryRecordAsync(location, token);

        /// <inheritdoc />
        public Task<bool> ExistsAsync(string location, CancellationToken token = default) => _Write.ExistsAsync(location, token);

        /// <inheritdoc />
        public Task<DateTime?> GetLastWriteUtcAsync(string location, CancellationToken token = default) => _Write.GetLastWriteUtcAsync(location, token);

        /// <inheritdoc />
        public string? ResolveLocation(string containerId, string extentId) => _Write.ResolveLocation(containerId, extentId);

        /// <inheritdoc />
        public string ExtentIdOf(string location) => _Write.ExtentIdOf(location);

        /// <inheritdoc />
        public Task<string> WriteBackupExportAsync(string backupId, System.IO.Stream content, CancellationToken token = default) => _Write.WriteBackupExportAsync(backupId, content, token);

        /// <inheritdoc />
        public Task<System.IO.Stream?> OpenBackupExportAsync(string backupId, CancellationToken token = default) => _Write.OpenBackupExportAsync(backupId, token);

        /// <inheritdoc />
        public Task<bool> DeleteBackupExportAsync(string backupId, CancellationToken token = default) => _Write.DeleteBackupExportAsync(backupId, token);

        /// <inheritdoc />
        public Task<string> WriteSnapshotManifestAsync(string snapshotId, System.IO.Stream content, CancellationToken token = default) => _Write.WriteSnapshotManifestAsync(snapshotId, content, token);

        /// <inheritdoc />
        public Task<System.IO.Stream?> OpenSnapshotManifestAsync(string snapshotId, CancellationToken token = default) => _Write.OpenSnapshotManifestAsync(snapshotId, token);

        /// <inheritdoc />
        public Task<bool> DeleteSnapshotManifestAsync(string snapshotId, CancellationToken token = default) => _Write.DeleteSnapshotManifestAsync(snapshotId, token);

        /// <inheritdoc />
        public Task<IReadOnlyList<string>> ListSnapshotManifestsAsync(CancellationToken token = default) => _Write.ListSnapshotManifestsAsync(token);

        /// <inheritdoc />
        public Task DeleteContainerManifestAsync(string containerId, CancellationToken token = default) => _Write.DeleteContainerManifestAsync(containerId, token);

        /// <inheritdoc />
        public async Task<bool> HasExtentFilesAsync(string containerId, CancellationToken token = default)
        {
            foreach (IExtentStorageDriver driver in _Drivers)
            {
                if (await driver.HasExtentFilesAsync(containerId, token).ConfigureAwait(false)) return true;
            }
            return false;
        }

        /// <inheritdoc />
        public IEnumerable<string> EnumerateExtentLocations() => _Write.EnumerateExtentLocations();

        /// <inheritdoc />
        public IAsyncEnumerable<string> EnumerateExtentLocationsAsync(CancellationToken token = default) => _Write.EnumerateExtentLocationsAsync(token);

        /// <inheritdoc />
        public Task WriteContainerManifestAsync(ContainerManifest manifest, CancellationToken token = default) => _Write.WriteContainerManifestAsync(manifest, token);

        /// <inheritdoc />
        public Task<ContainerManifest?> ReadContainerManifestAsync(string containerId, CancellationToken token = default) => _Write.ReadContainerManifestAsync(containerId, token);

        /// <inheritdoc />
        public Task<IReadOnlyList<ContainerManifest>> ReadAllContainerManifestsAsync(CancellationToken token = default) => _Write.ReadAllContainerManifestsAsync(token);

        /// <inheritdoc />
        public Task WriteFunctionManifestAsync(FunctionLibraryManifest manifest, CancellationToken token = default) => _Write.WriteFunctionManifestAsync(manifest, token);

        /// <inheritdoc />
        public Task<FunctionLibraryManifest?> ReadFunctionManifestAsync(string scope, CancellationToken token = default) => _Write.ReadFunctionManifestAsync(scope, token);

        /// <inheritdoc />
        public Task<IReadOnlyList<FunctionLibraryManifest>> ReadAllFunctionManifestsAsync(ICollection<string> problems, CancellationToken token = default) => _Write.ReadAllFunctionManifestsAsync(problems, token);

        /// <inheritdoc />
        public async Task DeleteContainerAsync(string containerId, CancellationToken token = default)
        {
            foreach (IExtentStorageDriver driver in _Drivers) await driver.DeleteContainerAsync(containerId, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<StorageCapacity> GetCapacityAsync(CancellationToken token = default) => _Write.GetCapacityAsync(token);

        /// <inheritdoc />
        public async Task<int> CleanupTempFilesAsync(TimeSpan olderThan, CancellationToken token = default)
        {
            int removed = 0;
            foreach (IExtentStorageDriver driver in _Drivers) removed += await driver.CleanupTempFilesAsync(olderThan, token).ConfigureAwait(false);
            return removed;
        }

        /// <inheritdoc />
        public Task<MultipartStageResult> WritePartAsync(string uploadId, int partNumber, System.IO.Stream payload, CancellationToken token = default) => _Write.WritePartAsync(uploadId, partNumber, payload, token);

        /// <inheritdoc />
        public Task<System.IO.Stream> OpenPartAsync(string location, CancellationToken token = default) => _Write.OpenPartAsync(location, token);

        /// <inheritdoc />
        public Task<bool> DeletePartAsync(string location, CancellationToken token = default) => _Write.DeletePartAsync(location, token);

        /// <inheritdoc />
        public Task DeletePartsAsync(string uploadId, CancellationToken token = default) => _Write.DeletePartsAsync(uploadId, token);

        /// <inheritdoc />
        public Task<int> CleanupOrphanedPartsAsync(TimeSpan olderThan, IReadOnlyCollection<string> knownUploadIds, CancellationToken token = default) => _Write.CleanupOrphanedPartsAsync(olderThan, knownUploadIds, token);

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            foreach (IExtentStorageDriver driver in _Drivers)
            {
                if (driver is IAsyncDisposable disposable) await disposable.DisposeAsync().ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods

        private void Add(IExtentStorageDriver driver)
        {
            if (!_ByType.TryAdd(driver.Type, driver)) throw new ArgumentException("Two storage drivers have the type " + driver.Type + ".");
            _Drivers.Add(driver);
        }

        #endregion
    }
}
