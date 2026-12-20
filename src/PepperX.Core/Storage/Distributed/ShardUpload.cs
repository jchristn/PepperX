namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.StorageNode.Core;

    /// <summary>
    /// One shard on its way to a storage node.
    /// </summary>
    internal sealed class ShardUpload : IDisposable
    {
        internal int Index { get; }

        internal TopologyVolume? Volume { get; set; } = null;

        internal ExtentShard Row { get; set; } = new ExtentShard();

        internal IShardWriter? Writer { get; set; } = null;

        /// <summary>
        /// What is being sent now, or was last. It never fails: it clears <see cref="IsAlive"/>.
        /// </summary>
        internal Task Current { get; set; } = Task.CompletedTask;

        internal bool IsAlive { get; set; } = false;

        internal bool IsComplete { get; set; } = false;

        /// <summary>
        /// Whether the write did not wait as long for this shard as it usually does. Being late then says nothing about the storage node.
        /// </summary>
        internal bool IsCutShort { get; set; } = false;

        internal string? Error { get; set; } = null;

        internal long BodyBytes { get; set; } = 0;

        internal string BodySha256 { get; set; } = String.Empty;

        /// <summary>
        /// Rows of storage nodes that were tried before the current one. What landed there is to be removed.
        /// </summary>
        internal List<ExtentShard> Abandoned { get; } = new List<ExtentShard>();

        /// <summary>
        /// Digest of the body of this shard. Null with replication, where it is that of the extent.
        /// </summary>
        internal IncrementalHash? Hash { get; }

        internal CancellationTokenSource Stop { get; }

        internal ShardUpload(int index, bool hashes, CancellationToken token)
        {
            Index = index;
            Hash = hashes ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            Stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        }

        internal ShardResult ToResult()
        {
            return new ShardResult { ShardIndex = Index, Generation = Row.Generation, State = IsComplete ? ShardStateEnum.Durable : ShardStateEnum.Missing, SizeBytes = BodyBytes, BodySha256 = BodySha256 };
        }

        internal async Task CloseAsync()
        {
            IShardWriter? writer = Writer;
            Writer = null;
            if (writer == null) return;
            try
            {
                await writer.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // The shard counts as lost already.
                Error ??= ex.Message;
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Hash?.Dispose();
            Stop.Dispose();
        }
    }
}
