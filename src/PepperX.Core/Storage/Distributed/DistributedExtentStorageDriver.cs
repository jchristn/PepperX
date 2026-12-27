namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Buffers;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Runtime.CompilerServices;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;
    using PepperX.Core.Serialization;
    using PepperX.Core.Services;
    using PepperX.Core.Storage.Format;
    using PepperX.Core.Telemetry;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;
    using SyslogLogging;

    /// <summary>
    /// Keeps extents as shards on storage nodes: copies, or data and parity shards, as the protection policy of their container says.
    /// Which shard is where stands in the database. Manifests, parts, and exports are extents too.
    /// </summary>
    public sealed class DistributedExtentStorageDriver : IExtentStorageDriver, IAsyncDisposable
    {
        #region Public-Members

        /// <inheritdoc />
        public StorageDriverTypeEnum Type => StorageDriverTypeEnum.Distributed;

        /// <inheritdoc />
        public string Name => "Distributed";

        /// <inheritdoc />
        public bool DeletesWithRow => true;

        /// <summary>
        /// The storage nodes.
        /// </summary>
        public StorageCluster Cluster { get; }

        #endregion

        #region Private-Members

        private const int _MaxPeekBytes = Constants.MaxSmallObjectBytes;
        private const int _ListPage = 1000;
        private const int _ManifestParallelism = 16;
        private static readonly PepperXSerializer _Serializer = new PepperXSerializer();
        private readonly IExtentShardMethods _Shards;
        private readonly LoggingModule? _Logging;
        private readonly ExtentShardWriter _Writer;
        private readonly ExtentShardReader _Reader;
        private readonly ShardDeleter _Deleter;
        private readonly ExtentRepairer _Repairer;
        private readonly ConcurrentDictionary<string, UnflushedExtent> _Unflushed = new ConcurrentDictionary<string, UnflushedExtent>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the driver.
        /// </summary>
        /// <param name="cluster">Storage nodes.</param>
        /// <param name="shards">Shard rows.</param>
        /// <param name="logging">Logging. May be null.</param>
        public DistributedExtentStorageDriver(StorageCluster cluster, IExtentShardMethods shards, LoggingModule? logging = null)
        {
            Cluster = cluster ?? throw new ArgumentNullException(nameof(cluster));
            _Shards = shards ?? throw new ArgumentNullException(nameof(shards));
            _Logging = logging;
            _Writer = new ExtentShardWriter(cluster, shards, logging);
            _Reader = new ExtentShardReader(cluster, shards, logging);
            _Deleter = new ShardDeleter(cluster, shards, logging);
            _Reader.Unflushed = extentId => _Unflushed.TryGetValue(extentId, out UnflushedExtent? extent) ? extent.Outcome.ToStored() : null;
            _Repairer = new ExtentRepairer(cluster, shards, _Reader, logging);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task InitializeAsync(CancellationToken token = default)
        {
            await Cluster.StartAsync(token).ConfigureAwait(false);
            PepperXTelemetry.SetStorageCapacityProvider(() =>
            {
                StorageCapacity capacity = Cluster.Topology.ReadCapacity();
                return new StorageCapacitySnapshot(capacity.TotalBytes, capacity.FreeBytes);
            });
            _Deleter.Start();
        }

        /// <summary>
        /// Run the driver's jobs on a controller's job host, and register their kinds with it.
        /// </summary>
        /// <param name="jobs">Job host.</param>
        /// <exception cref="ArgumentNullException"><paramref name="jobs"/> is null.</exception>
        public void UseJobs(JobHostService jobs)
        {
            ArgumentNullException.ThrowIfNull(jobs);
            _Deleter.UseJobs(jobs);
        }

        /// <inheritdoc />
        public string? ResolveLocation(string containerId, string extentId)
        {
            return containerId + "/" + extentId;
        }

        /// <inheritdoc />
        public string ExtentIdOf(string location)
        {
            return String.IsNullOrEmpty(location) ? String.Empty : location.Substring(location.LastIndexOf('/') + 1);
        }

        /// <inheritdoc />
        public Task<ExtentWriteResult> WriteAsync(ExtentHeader header, Stream payload, CancellationToken token = default)
        {
            return WriteAsync(header, payload, false, token);
        }

        /// <inheritdoc />
        public Task<ExtentWriteResult> WriteAsync(ExtentHeader header, Stream payload, bool deferFlush, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(header);
            ArgumentNullException.ThrowIfNull(payload);
            return MeasureAsync("write", async () =>
            {
                ShardWriteRequest request = new ShardWriteRequest { ExtentId = header.ExtentId, ContainerId = header.ContainerId, Header = header, DeferFlush = deferFlush, IsVolatile = MayLiveInRam(header.ContainerId) };
                ShardWriteOutcome outcome = await WriteShardsAsync(request, payload, Cluster.Topology.PolicyOf(header.ContainerId), false, token).ConfigureAwait(false);
                string location = header.ContainerId + "/" + header.ExtentId;
                if (deferFlush) _Unflushed[header.ExtentId] = new UnflushedExtent(outcome, request);
                else await ConfirmAsync(outcome, token).ConfigureAwait(false);
                return new ExtentWriteResult(header.SizeBytes, header.Sha256, outcome.Md5, location);
            });
        }

        /// <inheritdoc />
        public async Task FlushAsync(IReadOnlyList<string> locations, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(locations);
            List<UnflushedExtent> extents = new List<UnflushedExtent>();
            foreach (string location in locations)
            {
                if (_Unflushed.TryRemove(ExtentIdOf(location), out UnflushedExtent? extent)) extents.Add(extent);
            }
            if (extents.Count == 0) return;
            await MeasureAsync("flush", async () =>
            {
                List<ExtentShard> shards = extents.SelectMany(extent => extent.Outcome.Rows).Where(row => row.State == ShardStateEnum.Durable).ToList();
                await Task.WhenAll(shards.GroupBy(shard => shard.StorageNodeId!).Select(group => FlushOnAsync(group.Key, group.ToList(), token))).ConfigureAwait(false);
                await Task.WhenAll(extents.ConvertAll(extent => ConfirmFlushedAsync(extent, token))).ConfigureAwait(false);
                return true;
            }).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<ExtentHeader> ReadHeaderAsync(string location, CancellationToken token = default)
        {
            return MeasureAsync("read_header", async () =>
            {
                ShardDescription description = await DescribeAsync(ExtentIdOf(location), token).ConfigureAwait(false);
                return HeaderOf(description);
            });
        }

        /// <inheritdoc />
        public Task<ExtentPayloadStream> OpenReadAsync(string location, bool verifyChecksum, CancellationToken token = default)
        {
            return MeasureAsync("read", async () =>
            {
                StoredExtent extent = await _Reader.RequireAsync(ExtentIdOf(location), token).ConfigureAwait(false);
                if (verifyChecksum)
                {
                    using (Stream stream = await OpenAsync(extent, 0, extent.SizeBytes, token).ConfigureAwait(false))
                    {
                        string actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
                        if (!String.Equals(actual, extent.Sha256, StringComparison.OrdinalIgnoreCase))
                            throw new ExtentCorruptException("Checksum mismatch in extent '" + extent.ExtentId + "': expected " + extent.Sha256 + ", computed " + actual + ".");
                    }
                    extent = await _Reader.RequireAsync(extent.ExtentId, token).ConfigureAwait(false);
                }
                ExtentPayloadStream payload = await OpenPayloadAsync(extent, 0, extent.SizeBytes, token).ConfigureAwait(false);
                PepperXTelemetry.AddStorageBytesRead(extent.SizeBytes);
                return payload;
            });
        }

        /// <inheritdoc />
        public Task<ExtentPayloadStream> OpenReadRangeAsync(string location, long offset, long count, CancellationToken token = default)
        {
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            return MeasureAsync("read_range", async () =>
            {
                StoredExtent extent = await _Reader.RequireAsync(ExtentIdOf(location), token).ConfigureAwait(false);
                if (offset > extent.SizeBytes) throw new ArgumentOutOfRangeException(nameof(offset), "Offset is beyond the end of the payload.");
                long window = Math.Min(count, extent.SizeBytes - offset);
                ExtentPayloadStream payload = await OpenPayloadAsync(extent, offset, window, token).ConfigureAwait(false);
                PepperXTelemetry.AddStorageBytesRead(window);
                return payload;
            });
        }

        /// <inheritdoc />
        public Task<bool> DeleteAsync(string location, CancellationToken token = default)
        {
            return MeasureAsync("delete", async () =>
            {
                string extentId = ExtentIdOf(location);
                _Unflushed.TryRemove(extentId, out _);
                _Reader.Forget(extentId);
                int released = await _Shards.ReleaseAsync(new string[] { extentId }, token).ConfigureAwait(false);
                await _Shards.DeleteSystemAsync(SystemExtentKindEnum.ExpiryRecord, extentId, null, token).ConfigureAwait(false);
                _Deleter.Wake();
                return released > 0;
            });
        }

        /// <inheritdoc />
        public void ExtentsDeleted()
        {
            _Deleter.Wake();
        }

        /// <inheritdoc />
        public async Task<StorageRebuildResult> RebuildAsync(bool mutate, CancellationToken token = default)
        {
            StorageRebuildResult result = await new ShardRebuilder(Cluster, Cluster.Db, _Logging).RunAsync(mutate, token).ConfigureAwait(false);
            if (!mutate) return result;
            // The other direction: rows whose files are gone.
            InventoryComparer comparer = new InventoryComparer(Cluster.Db, () => TimeSpan.FromSeconds(Cluster.Settings.OrphanGraceSeconds), TimeSpan.Zero, _Logging);
            foreach (TopologyNode node in Cluster.Topology.StorageNodes.Values)
            {
                if (node.IsReadable) await comparer.CompareAsync(node, token).ConfigureAwait(false);
            }
            return result;
        }

        /// <summary>
        /// Remove the files of an extent that has no rows: those of a write that was stopped just as a storage node kept its shard.
        /// </summary>
        internal async Task RemoveLeftoversAsync(string extentId, CancellationToken token)
        {
            StorageTopology topology = Cluster.Topology;
            int shards = topology.Policies.Values.Max(policy => Math.Max(policy.Copies ?? 0, (policy.DataShards ?? 0) + (policy.ParityShards ?? 0)));
            foreach (TopologyNode node in topology.StorageNodes.Values)
            {
                if (!node.IsReadable) continue;
                for (int i = 0; i < shards; i++) await node.Link!.Client.DeleteAsync(new ShardId(extentId, i, 1), token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Remove every shard that is due from its storage node now, rather than in the background.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Shards that were due.</returns>
        public async Task<int> DeleteDueShardsAsync(CancellationToken token = default)
        {
            int total = 0;
            while (true)
            {
                int count = await _Deleter.DeleteBatchAsync(token).ConfigureAwait(false);
                if (count == 0) return total;
                total += count;
            }
        }

        /// <inheritdoc />
        public Task WriteExpiryRecordAsync(string location, ExtentExpiryRecord record, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(record);
            return WriteSystemJsonAsync(SystemExtentKindEnum.ExpiryRecord, ExtentIdOf(location), record, token);
        }

        /// <inheritdoc />
        public Task<ExtentExpiryRecord?> ReadExpiryRecordAsync(string location, CancellationToken token = default)
        {
            return ReadSystemJsonAsync<ExtentExpiryRecord>(SystemExtentKindEnum.ExpiryRecord, ExtentIdOf(location), token);
        }

        /// <inheritdoc />
        public async Task<bool> ExistsAsync(string location, CancellationToken token = default)
        {
            StoredExtent? extent = await _Reader.LoadAsync(ExtentIdOf(location), true, token).ConfigureAwait(false);
            return extent != null && extent.Shards.Count(shard => shard != null && shard.State == ShardStateEnum.Durable) >= StripeMath.ShardsToRead(extent.Layout);
        }

        /// <inheritdoc />
        public Task<DateTime?> GetLastWriteUtcAsync(string location, CancellationToken token = default)
        {
            return _Shards.ReadCreatedUtcAsync(ExtentIdOf(location), token);
        }

        /// <inheritdoc />
        public Task<bool> HasExtentFilesAsync(string containerId, CancellationToken token = default)
        {
            // Nothing of a container is stored together, so deleting its manifest endangers no extent.
            return Task.FromResult(false);
        }

        /// <inheritdoc />
        public IEnumerable<string> EnumerateExtentLocations()
        {
            string? after = null;
            while (true)
            {
                List<string> page = _Shards.ListLocationsAsync(after, _ListPage).GetAwaiter().GetResult();
                foreach (string location in page) yield return location;
                if (page.Count < _ListPage) yield break;
                after = ExtentIdOf(page[page.Count - 1]);
            }
        }

        /// <inheritdoc />
        public async IAsyncEnumerable<string> EnumerateExtentLocationsAsync([EnumeratorCancellation] CancellationToken token = default)
        {
            string? after = null;
            while (true)
            {
                List<string> page = await _Shards.ListLocationsAsync(after, _ListPage, token).ConfigureAwait(false);
                foreach (string location in page) yield return location;
                if (page.Count < _ListPage) yield break;
                after = ExtentIdOf(page[page.Count - 1]);
            }
        }

        /// <inheritdoc />
        public async Task WriteContainerManifestAsync(ContainerManifest manifest, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(manifest);
            if (manifest.ProtectionPolicyId != null)
            {
                // Another controller may have made the policy a moment ago.
                if (!Cluster.Topology.Policies.ContainsKey(manifest.ProtectionPolicyId)) await Cluster.RefreshAsync(token).ConfigureAwait(false);
                manifest.ProtectionPolicy = Cluster.Topology.Policies.GetValueOrDefault(manifest.ProtectionPolicyId);
            }
            await WriteSystemJsonAsync(SystemExtentKindEnum.ContainerManifest, manifest.Id, manifest, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<ContainerManifest?> ReadContainerManifestAsync(string containerId, CancellationToken token = default)
        {
            return ReadSystemJsonAsync<ContainerManifest>(SystemExtentKindEnum.ContainerManifest, containerId, token);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<ContainerManifest>> ReadAllContainerManifestsAsync(CancellationToken token = default)
        {
            return await ReadAllSystemJsonAsync<ContainerManifest>(SystemExtentKindEnum.ContainerManifest, null, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task DeleteContainerManifestAsync(string containerId, CancellationToken token = default)
        {
            return DeleteSystemAsync(SystemExtentKindEnum.ContainerManifest, containerId, null, token);
        }

        /// <inheritdoc />
        public Task DeleteContainerAsync(string containerId, CancellationToken token = default)
        {
            return DeleteSystemAsync(SystemExtentKindEnum.ContainerManifest, containerId, null, token);
        }

        /// <inheritdoc />
        public Task WriteFunctionManifestAsync(FunctionLibraryManifest manifest, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(manifest);
            return WriteSystemJsonAsync(SystemExtentKindEnum.FunctionManifest, ScopeOf(manifest.Scope), manifest, token);
        }

        /// <inheritdoc />
        public Task<FunctionLibraryManifest?> ReadFunctionManifestAsync(string scope, CancellationToken token = default)
        {
            return ReadSystemJsonAsync<FunctionLibraryManifest>(SystemExtentKindEnum.FunctionManifest, ScopeOf(scope), token);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<FunctionLibraryManifest>> ReadAllFunctionManifestsAsync(ICollection<string> problems, CancellationToken token = default)
        {
            return await ReadAllSystemJsonAsync<FunctionLibraryManifest>(SystemExtentKindEnum.FunctionManifest, problems, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<string> WriteBackupExportAsync(string backupId, Stream content, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(content);
            return MeasureAsync("write_backup_export", async () =>
            {
                await WriteSystemAsync(SystemExtentKindEnum.BackupExport, backupId, String.Empty, content, false, token).ConfigureAwait(false);
                return "backups/" + backupId;
            });
        }

        /// <inheritdoc />
        public async Task<Stream?> OpenBackupExportAsync(string backupId, CancellationToken token = default)
        {
            return await OpenSystemAsync(SystemExtentKindEnum.BackupExport, backupId, String.Empty, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<bool> DeleteBackupExportAsync(string backupId, CancellationToken token = default)
        {
            return DeleteSystemAsync(SystemExtentKindEnum.BackupExport, backupId, null, token);
        }

        /// <inheritdoc />
        public Task<string> WriteSnapshotManifestAsync(string snapshotId, Stream content, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(content);
            return MeasureAsync("write_snapshot_manifest", async () =>
            {
                await WriteSystemAsync(SystemExtentKindEnum.SnapshotManifest, snapshotId, String.Empty, content, false, token).ConfigureAwait(false);
                return "snapshots/" + snapshotId;
            });
        }

        /// <inheritdoc />
        public async Task<Stream?> OpenSnapshotManifestAsync(string snapshotId, CancellationToken token = default)
        {
            return await OpenSystemAsync(SystemExtentKindEnum.SnapshotManifest, snapshotId, String.Empty, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<bool> DeleteSnapshotManifestAsync(string snapshotId, CancellationToken token = default)
        {
            return DeleteSystemAsync(SystemExtentKindEnum.SnapshotManifest, snapshotId, null, token);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<string>> ListSnapshotManifestsAsync(CancellationToken token = default)
        {
            List<SystemExtent> rows = await _Shards.ReadSystemAsync(SystemExtentKindEnum.SnapshotManifest, null, null, token).ConfigureAwait(false);
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (SystemExtent row in rows) ids.Add(row.Scope);
            return new List<string>(ids);
        }

        /// <inheritdoc />
        public Task<bool> WriteObjectManifestAsync(PepperX.Core.Storage.Manifest.ManifestSegment segment, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(segment);
            return MeasureAsync("write_object_manifest", async () =>
            {
                byte[] json = System.Text.Encoding.UTF8.GetBytes(_Serializer.SerializeJson(segment, false) ?? "null");
                using (MemoryStream payload = new MemoryStream(json, false))
                {
                    await WriteSystemAsync(SystemExtentKindEnum.ObjectManifest, segment.ContainerId, SegmentName(segment.Segment), payload, true, token).ConfigureAwait(false);
                }
                return true;
            });
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<PepperX.Core.Storage.Manifest.ManifestSegment>> ReadObjectManifestsAsync(ICollection<string>? problems, CancellationToken token = default)
        {
            return await ReadAllSystemJsonAsync<PepperX.Core.Storage.Manifest.ManifestSegment>(SystemExtentKindEnum.ObjectManifest, problems, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<bool> DeleteObjectManifestAsync(string containerId, long segment, CancellationToken token = default)
        {
            return DeleteSystemAsync(SystemExtentKindEnum.ObjectManifest, containerId, SegmentName(segment), token);
        }

        // Fixed width, so names sort as numbers.
        private static string SegmentName(long segment)
        {
            return segment.ToString("D20", System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <inheritdoc />
        public Task<StorageCapacity> GetCapacityAsync(CancellationToken token = default)
        {
            return Task.FromResult(Cluster.Topology.ReadCapacity());
        }

        /// <inheritdoc />
        public Task<int> CleanupTempFilesAsync(TimeSpan olderThan, CancellationToken token = default)
        {
            // Storage nodes clean up after themselves. A write that was never flushed is abandoned, and its shards with its intent row.
            foreach (KeyValuePair<string, UnflushedExtent> item in _Unflushed)
            {
                if (DateTime.UtcNow - item.Value.WrittenUtc > olderThan) _Unflushed.TryRemove(item.Key, out _);
            }
            return Task.FromResult(0);
        }

        /// <inheritdoc />
        public Task<MultipartStageResult> WritePartAsync(string uploadId, int partNumber, Stream payload, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(payload);
            return MeasureAsync("write_part", async () =>
            {
                string name = partNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
                ExtentHeader header = await WriteSystemAsync(SystemExtentKindEnum.Part, uploadId, name, payload, false, token).ConfigureAwait(false);
                return new MultipartStageResult(header.SizeBytes, header.Md5 ?? String.Empty, header.Sha256, "parts/" + uploadId + "/" + name);
            });
        }

        /// <inheritdoc />
        public async Task<Stream> OpenPartAsync(string location, CancellationToken token = default)
        {
            string[] names = PartOf(location);
            return await OpenSystemAsync(SystemExtentKindEnum.Part, names[1], names[2], token).ConfigureAwait(false) ?? throw new FileNotFoundException("Staged part not found: " + location, location);
        }

        /// <inheritdoc />
        public Task<bool> DeletePartAsync(string location, CancellationToken token = default)
        {
            string[] names = PartOf(location);
            return DeleteSystemAsync(SystemExtentKindEnum.Part, names[1], names[2], token);
        }

        /// <inheritdoc />
        public Task DeletePartsAsync(string uploadId, CancellationToken token = default)
        {
            return DeleteSystemAsync(SystemExtentKindEnum.Part, uploadId, null, token);
        }

        /// <inheritdoc />
        public async Task<int> CleanupOrphanedPartsAsync(TimeSpan olderThan, IReadOnlyCollection<string> knownUploadIds, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(knownUploadIds);
            HashSet<string> known = new HashSet<string>(knownUploadIds, StringComparer.Ordinal);
            DateTime limit = DateTime.UtcNow - olderThan;
            int removed = 0;
            foreach (IGrouping<string, SystemExtent> upload in (await _Shards.ReadSystemAsync(SystemExtentKindEnum.Part, null, null, token).ConfigureAwait(false)).GroupBy(part => part.Scope))
            {
                if (known.Contains(upload.Key) || upload.Max(part => part.CreatedUtc) > limit) continue;
                await DeletePartsAsync(upload.Key, token).ConfigureAwait(false);
                removed++;
            }
            return removed;
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            await _Deleter.DisposeAsync().ConfigureAwait(false);
            await Cluster.DisposeAsync().ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private static async Task<T> MeasureAsync<T>(string operation, Func<Task<T>> body)
        {
            long started = Stopwatch.GetTimestamp();
            using (Activity? activity = PepperXTelemetry.StartActivity("storage." + operation, ActivityKind.Internal))
            {
                bool succeeded = false;
                try
                {
                    T result = await body().ConfigureAwait(false);
                    succeeded = true;
                    return result;
                }
                catch (Exception ex)
                {
                    PepperXTelemetry.RecordException(activity, ex);
                    throw;
                }
                finally
                {
                    PepperXTelemetry.RecordStorage(operation, Stopwatch.GetElapsedTime(started).TotalSeconds, succeeded);
                }
            }
        }

        private static string[] PartOf(string location)
        {
            if (String.IsNullOrEmpty(location)) throw new ArgumentNullException(nameof(location));
            string[] names = location.Split('/');
            if (names.Length != 3 || names[0] != "parts") throw new ArgumentException("Not the location of a staged part: " + location, nameof(location));
            return names;
        }

        private static string ScopeOf(string? scope)
        {
            // A scope is never empty in the table.
            return String.IsNullOrEmpty(scope) ? "_" : scope;
        }

        // A reader takes the attributes of an object from its header. The first shard that is opened brings it along.
        private async Task<ExtentPayloadStream> OpenPayloadAsync(StoredExtent extent, long offset, long count, CancellationToken token)
        {
            Stream stream = await OpenAsync(extent, offset, count, token).ConfigureAwait(false);
            try
            {
                ShardDescription? description = stream is ReplicaReadStream replica ? replica.Description : ((StripeReadStream)stream).Description;
                description ??= await DescribeAsync(extent.ExtentId, token).ConfigureAwait(false);
                return new ExtentPayloadStream(stream, HeaderOf(description), count);
            }
            catch (Exception)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>
        /// Put back the lost shards of an extent, and move those that are on a volume being drained.
        /// </summary>
        internal Task RestoreAsync(string extentId, ByteRateLimiter limiter, CancellationToken token)
        {
            return _Repairer.RestoreAsync(extentId, limiter, token);
        }

        /// <summary>
        /// Move one shard to another volume. False when there is nothing to move.
        /// </summary>
        internal Task<bool> MoveAsync(string extentId, int shardIndex, string sourceVolumeId, string destinationVolumeId, ByteRateLimiter limiter, CancellationToken token)
        {
            return _Repairer.MoveAsync(extentId, shardIndex, sourceVolumeId, destinationVolumeId, limiter, token);
        }

        /// <summary>
        /// Store an extent the way that the policy of its container asks for now.
        /// </summary>
        internal async Task ReprotectAsync(string extentId, ByteRateLimiter limiter, CancellationToken token)
        {
            StoredExtent? extent = await _Reader.LoadAsync(extentId, true, token).ConfigureAwait(false);
            if (extent == null) return;
            ShardDescription description = await DescribeAsync(extentId, token).ConfigureAwait(false);
            ShardHead head = description.Head;
            bool isSystem = !String.IsNullOrEmpty(head.SystemKind);
            SystemExtentKindEnum kind = isSystem ? Enum.Parse<SystemExtentKindEnum>(head.SystemKind!) : SystemExtentKindEnum.Part;
            bool isVolatile = isSystem ? Cluster.Topology.IsAllInRam : MayLiveInRam(head.ContainerId);
            string? scope = null;
            if (isSystem && kind == SystemExtentKindEnum.ObjectManifest && head.SystemName != null)
            {
                // Segment numbers come from one sequence, so the name alone finds the segment's container.
                List<SystemExtent> named = await _Shards.ReadSystemAsync(kind, null, head.SystemName, token).ConfigureAwait(false);
                if (named.Count > 0) scope = named[0].Scope;
            }
            ProtectionPolicy policy = isSystem ? SystemPolicyOf(kind, scope) : Cluster.Topology.PolicyOf(head.ContainerId);
            bool isCopied = policy.Scheme == ProtectionSchemeEnum.ErasureCoding
                && (extent.SizeBytes < Math.Min(policy.SmallObjectReplicationBelowBytes ?? 0, _MaxPeekBytes) || (isSystem && kind != SystemExtentKindEnum.Part && kind != SystemExtentKindEnum.BackupExport && kind != SystemExtentKindEnum.SnapshotManifest));
            ShardLayout layout = LayoutOf(policy, isCopied);
            ShardLayout current = extent.Layout;
            if (layout.Scheme == current.Scheme && layout.ShardCount == current.ShardCount && layout.DataShards == current.DataShards && layout.ChunkBytes == current.ChunkBytes)
            {
                if (current.PolicyId != policy.Id || current.MinWriteShards != layout.MinWriteShards) await _Shards.SetPolicyAsync(extentId, policy.Id, layout.MinWriteShards, token).ConfigureAwait(false);
                await _Repairer.RestoreAsync(extentId, limiter, token, isVolatile).ConfigureAwait(false);
                return;
            }

            layout.LayoutVersion = current.LayoutVersion + 1;
            ShardWriteRequest request = new ShardWriteRequest
            {
                ExtentId = extentId,
                ContainerId = head.ContainerId,
                Header = HeaderOf(description),
                Layout = layout,
                Level = policy.FailureDomainLevel,
                PolicyName = policy.Name,
                IsReplacement = true,
                IsVolatile = isVolatile,
                Limiter = limiter
            };
            request.Header.SizeBytes = extent.SizeBytes;
            request.Header.Sha256 = extent.Sha256;
            if (isSystem)
            {
                int slash = head.SystemName!.IndexOf('/');
                request.System = new SystemExtent { Id = extentId, Kind = kind, Scope = head.SystemName.Substring(0, slash), Name = head.SystemName.Substring(slash + 1), Version = head.SystemVersion };
            }
            using (Stream payload = await OpenAsync(extent, 0, extent.SizeBytes, token).ConfigureAwait(false))
            {
                request.Payload = payload;
                ShardWriteOutcome outcome = await _Writer.WriteAsync(request, token).ConfigureAwait(false);
                bool succeeded = false;
                try
                {
                    if (!String.Equals(outcome.Confirmation.ExtentSha256, extent.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new ExtentCorruptException("Extent '" + extentId + "' came out as " + outcome.Confirmation.ExtentSha256 + " when it was rewritten, and should be " + extent.Sha256 + ".");
                    List<ShardSwap> swaps = outcome.Rows.ConvertAll(row => new ShardSwap { ShardIndex = row.ShardIndex, Generation = row.Generation, SizeBytes = row.SizeBytes, BodySha256 = row.BodySha256 });
                    succeeded = await _Shards.SwapAsync(extentId, swaps, true, token).ConfigureAwait(false);
                }
                finally
                {
                    if (!succeeded) await _Shards.ReleasePendingAsync(outcome.Rows, CancellationToken.None).ConfigureAwait(false);
                    _Reader.Forget(extentId);
                }
            }
        }

        private bool MayLiveInRam(string containerId)
        {
            return Cluster.Topology.ProtectionOf(containerId)?.Volatile ?? false;
        }

        private static ExtentHeader HeaderOf(ShardDescription description)
        {
            ShardTrailer trailer = description.ReadTrailer();
            if (trailer.Header == null) throw new ExtentCorruptException("Shard " + description.Head.ToId() + " holds no extent header.");
            return _Serializer.DeserializeJson<ExtentHeader>(trailer.Header.Value.GetRawText());
        }

        // How to store an extent of this container. With erasure coding, a small one is copied: coding it would save no space.
        private static ShardLayout LayoutOf(ProtectionPolicy policy, bool isCopied)
        {
            ShardLayout layout = new ShardLayout { PolicyId = policy.Id, ChunkBytes = policy.ChunkBytes, MinWriteShards = policy.MinWriteShards };
            if (policy.Scheme == ProtectionSchemeEnum.Replication)
            {
                layout.ShardCount = policy.Copies ?? 1;
                return layout;
            }
            int data = policy.DataShards!.Value;
            int parity = policy.ParityShards!.Value;
            if (isCopied)
            {
                // As many may be lost as with the policy, after the write and during it.
                layout.ShardCount = parity + 1;
                layout.MinWriteShards = policy.MinWriteShards - data + 1;
                return layout;
            }
            layout.Scheme = ShardSchemeEnum.ErasureCoding;
            layout.DataShards = data;
            layout.ParityShards = parity;
            layout.ShardCount = data + parity;
            return layout;
        }

        private async Task<ShardWriteOutcome> WriteShardsAsync(ShardWriteRequest request, Stream payload, ProtectionPolicy policy, bool isCopied, CancellationToken token)
        {
            request.Payload = payload;
            request.PolicyName = policy.Name;
            request.Level = policy.FailureDomainLevel;
            byte[]? peeked = null;
            try
            {
                long threshold = policy.Scheme == ProtectionSchemeEnum.ErasureCoding ? Math.Min(policy.SmallObjectReplicationBelowBytes ?? 0, _MaxPeekBytes) : 0;
                if (!isCopied && threshold > 0)
                {
                    peeked = ArrayPool<byte>.Shared.Rent((int)threshold);
                    int count = await payload.ReadAtLeastAsync(peeked.AsMemory(0, (int)threshold), (int)threshold, false, token).ConfigureAwait(false);
                    isCopied = count < threshold;
                    request.Payload = new PrefixedReadStream(peeked, count, payload);
                }
                request.Layout = LayoutOf(policy, isCopied);
                ShardWriteOutcome outcome = await _Writer.WriteAsync(request, token).ConfigureAwait(false);
                if (!request.IsReplacement) PepperXTelemetry.AddStorageBytesWritten(request.Header.SizeBytes);
                return outcome;
            }
            finally
            {
                if (peeked != null) ArrayPool<byte>.Shared.Return(peeked);
            }
        }

        private async Task ConfirmAsync(ShardWriteOutcome outcome, CancellationToken token)
        {
            string extentId = outcome.Confirmation.ExtentId;
            bool confirmed = false;
            try
            {
                confirmed = await _Shards.ConfirmAsync(outcome.Confirmation, token).ConfigureAwait(false);
                if (!confirmed) throw new StorageUnavailableException("The write of extent '" + extentId + "' took too long and was given up. Retry.");
            }
            finally
            {
                // Also when it is not known whether the rows were written: nothing refers to the extent yet.
                if (!confirmed) await ReleaseQuietlyAsync(extentId).ConfigureAwait(false);
            }
            _Reader.Remember(outcome.ToStored());
            _Deleter.Wake();
        }

        private async Task ReleaseQuietlyAsync(string extentId)
        {
            try
            {
                await _Shards.ReleaseAsync(new string[] { extentId }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _Logging?.Debug("[DistributedExtentStorageDriver] could not give up the shards of " + extentId + ", the janitor will: " + ex.Message);
            }
        }

        private async Task FlushOnAsync(string storageNodeId, List<ExtentShard> shards, CancellationToken token)
        {
            string? failure = null;
            try
            {
                TopologyNode node = Cluster.Topology.StorageNodes[storageNodeId];
                using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    limit.CancelAfter(Cluster.Settings.WriteTimeoutMs);
                    List<ShardFlushResult> results = await node.Link!.Client.FlushAsync(shards.ConvertAll(shard => new ShardId(shard.ExtentId, shard.ShardIndex, shard.Generation)), limit.Token).ConfigureAwait(false);
                    HashSet<ShardId> flushed = new HashSet<ShardId>();
                    foreach (ShardFlushResult result in results)
                    {
                        if (result.Outcome == ShardFlushOutcomeEnum.Flushed) flushed.Add(new ShardId(result.ExtentId, result.ShardIndex, result.Generation));
                        else failure = result.Error ?? result.Outcome.ToString();
                    }
                    foreach (ExtentShard shard in shards)
                    {
                        if (!flushed.Contains(new ShardId(shard.ExtentId, shard.ShardIndex, shard.Generation))) shard.State = ShardStateEnum.Missing;
                    }
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                failure = ex.Message;
                foreach (ExtentShard shard in shards) shard.State = ShardStateEnum.Missing;
            }
            if (failure != null) _Logging?.Warn("[DistributedExtentStorageDriver] storage node " + storageNodeId + " could not flush " + shards.Count(shard => shard.State == ShardStateEnum.Missing) + " shard(s): " + failure);
        }

        private async Task ConfirmFlushedAsync(UnflushedExtent extent, CancellationToken token)
        {
            foreach (ExtentShard row in extent.Outcome.Rows)
            {
                if (row.State != ShardStateEnum.Missing) continue;
                ShardResult result = extent.Outcome.Confirmation.Shards.Find(candidate => candidate.ShardIndex == row.ShardIndex && candidate.Generation == row.Generation)!;
                result.State = ShardStateEnum.Missing;
            }
            int safe = extent.Outcome.Rows.Count(row => row.State == ShardStateEnum.Durable);
            if (safe < extent.Request.Needed)
            {
                await ReleaseQuietlyAsync(extent.Request.ExtentId).ConfigureAwait(false);
                throw ExtentShardWriter.TooFew(extent.Request, safe, null);
            }
            await ConfirmAsync(extent.Outcome, token).ConfigureAwait(false);
        }

        private async Task<Stream> OpenAsync(StoredExtent extent, long offset, long count, CancellationToken token)
        {
            if (extent.Layout.Scheme == ShardSchemeEnum.ErasureCoding) return await StripeReadStream.OpenAsync(_Reader, extent, offset, count, token).ConfigureAwait(false);
            return await ReplicaReadStream.OpenAsync(_Reader, extent, offset, count, token).ConfigureAwait(false);
        }

        // Every shard carries the header of the extent, so any one will do.
        private async Task<ShardDescription> DescribeAsync(string extentId, CancellationToken token)
        {
            StoredExtent extent = await _Reader.RequireAsync(extentId, token).ConfigureAwait(false);
            Exception? failure = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                foreach (ExtentShard shard in _Reader.Rank(extent))
                {
                    try
                    {
                        using (ShardContent content = await _Reader.OpenAsync(shard, 0, 0, true, token).ConfigureAwait(false))
                        {
                            return content.Description;
                        }
                    }
                    catch (Exception ex) when (ReplicaReadStream.IsFailure(ex, token))
                    {
                        failure = ex;
                    }
                }
                extent = await _Reader.LoadAsync(extentId, true, token).ConfigureAwait(false) ?? throw new FileNotFoundException("Extent '" + extentId + "' has no shards.", extentId);
            }
            throw await _Reader.TooFewAsync(extent, 0, failure, token).ConfigureAwait(false);
        }

        // F21: an object manifest segment carries inline content, so it is kept under its container's protection policy, as
        // the content would be in an extent. Every other system extent follows the default policy.
        private ProtectionPolicy SystemPolicyOf(SystemExtentKindEnum kind, string? scope)
        {
            if (kind == SystemExtentKindEnum.ObjectManifest && !String.IsNullOrEmpty(scope)) return Cluster.Topology.PolicyOf(scope);
            return Cluster.Topology.DefaultPolicy;
        }

        private async Task<ExtentHeader> WriteSystemAsync(SystemExtentKindEnum kind, string scope, string name, Stream payload, bool isCopied, CancellationToken token)
        {
            SystemExtent system = new SystemExtent { Id = IdGenerator.GenerateExtentId(), Kind = kind, Scope = scope, Name = name };
            await _Shards.BeginSystemAsync(system, token).ConfigureAwait(false);
            bool succeeded = false;
            try
            {
                ExtentHeader header = new ExtentHeader { ExtentId = system.Id, ContainerId = ExtentShardWriter.SystemContainerId };
                ShardWriteRequest request = new ShardWriteRequest { ExtentId = system.Id, ContainerId = header.ContainerId, Header = header, System = system, IsVolatile = Cluster.Topology.IsAllInRam };
                ShardWriteOutcome outcome = await WriteShardsAsync(request, payload, SystemPolicyOf(kind, scope), isCopied, token).ConfigureAwait(false);
                await ConfirmAsync(outcome, token).ConfigureAwait(false);
                system.SizeBytes = header.SizeBytes;
                if (!await _Shards.CommitSystemAsync(system, token).ConfigureAwait(false)) throw new StorageUnavailableException("The write of " + kind + " '" + scope + "' took too long and was given up. Retry.");
                succeeded = true;
                return header;
            }
            finally
            {
                _Deleter.Wake();
                if (!succeeded) await DiscardSystemAsync(system.Id).ConfigureAwait(false);
            }
        }

        private async Task DiscardSystemAsync(string extentId)
        {
            try
            {
                await _Shards.DeleteSystemAsync(extentId, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _Logging?.Debug("[DistributedExtentStorageDriver] could not give up system extent " + extentId + ", the janitor will: " + ex.Message);
            }
        }

        private async Task WriteSystemJsonAsync<T>(SystemExtentKindEnum kind, string scope, T value, CancellationToken token)
        {
            byte[] json = System.Text.Encoding.UTF8.GetBytes(_Serializer.SerializeJson(value!, false) ?? "null");
            using (MemoryStream payload = new MemoryStream(json, false))
            {
                await WriteSystemAsync(kind, scope, String.Empty, payload, true, token).ConfigureAwait(false);
            }
        }

        private async Task<T?> ReadSystemJsonAsync<T>(SystemExtentKindEnum kind, string scope, CancellationToken token) where T : class
        {
            using (Stream? stream = await OpenSystemAsync(kind, scope, String.Empty, token).ConfigureAwait(false))
            {
                return stream == null ? null : await ParseAsync<T>(stream, token).ConfigureAwait(false);
            }
        }

        private static async Task<T> ParseAsync<T>(Stream stream, CancellationToken token)
        {
            using (MemoryStream json = new MemoryStream())
            {
                await stream.CopyToAsync(json, token).ConfigureAwait(false);
                return _Serializer.DeserializeJson<T>(json.ToArray());
            }
        }

        private async Task<List<T>> ReadAllSystemJsonAsync<T>(SystemExtentKindEnum kind, ICollection<string>? problems, CancellationToken token) where T : class
        {
            List<SystemExtent> rows = await _Shards.ReadSystemAsync(kind, null, null, token).ConfigureAwait(false);
            T?[] values = new T?[rows.Count];
            ParallelOptions options = new ParallelOptions { MaxDegreeOfParallelism = _ManifestParallelism, CancellationToken = token };
            await Parallel.ForEachAsync(Enumerable.Range(0, rows.Count), options, async (i, ct) =>
            {
                try
                {
                    StoredExtent extent = await _Reader.RequireAsync(rows[i].Id, ct).ConfigureAwait(false);
                    using (Stream stream = await OpenAsync(extent, 0, extent.SizeBytes, ct).ConfigureAwait(false))
                    {
                        values[i] = await ParseAsync<T>(stream, ct).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    string text = "Unreadable " + kind + " '" + rows[i].Scope + "': " + ex.Message;
                    _Logging?.Warn("[DistributedExtentStorageDriver] " + text);
                    if (problems == null) return;
                    lock (problems) problems.Add(text);
                }
            }).ConfigureAwait(false);
            return values.OfType<T>().ToList();
        }

        private async Task<Stream?> OpenSystemAsync(SystemExtentKindEnum kind, string scope, string name, CancellationToken token)
        {
            for (int attempt = 0; ; attempt++)
            {
                List<SystemExtent> rows = await _Shards.ReadSystemAsync(kind, scope, name, token).ConfigureAwait(false);
                if (rows.Count == 0) return null;
                try
                {
                    StoredExtent extent = await _Reader.RequireAsync(rows[0].Id, token).ConfigureAwait(false);
                    return await OpenAsync(extent, 0, extent.SizeBytes, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (attempt < 2 && (ex is FileNotFoundException || ex is StorageUnavailableException))
                {
                    // A newer version may have replaced it between the two reads.
                    _Logging?.Debug("[DistributedExtentStorageDriver] looking for " + kind + " '" + scope + "' again: " + ex.Message);
                }
            }
        }

        private async Task<bool> DeleteSystemAsync(SystemExtentKindEnum kind, string scope, string? name, CancellationToken token)
        {
            int deleted = await _Shards.DeleteSystemAsync(kind, scope, name, token).ConfigureAwait(false);
            if (deleted > 0) _Deleter.Wake();
            return deleted > 0;
        }

        #endregion
    }
}
