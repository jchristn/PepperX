namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.IO;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Storage.Format;

    /// <summary>
    /// An extent to write as shards.
    /// </summary>
    internal sealed class ShardWriteRequest
    {
        internal string ExtentId { get; set; } = String.Empty;

        internal string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// Header to keep with every shard. Its size and digests are set.
        /// </summary>
        internal ExtentHeader Header { get; set; } = new ExtentHeader();

        internal Stream Payload { get; set; } = Stream.Null;

        internal ShardLayout Layout { get; set; } = new ShardLayout();

        internal FailureDomainLevelEnum Level { get; set; } = FailureDomainLevelEnum.Host;

        internal string PolicyName { get; set; } = String.Empty;

        internal bool DeferFlush { get; set; } = false;

        /// <summary>
        /// Whether the extent exists, and these shards are to take the place of those that it has.
        /// </summary>
        internal bool IsReplacement { get; set; } = false;

        /// <summary>
        /// Whether the extent may live in RAM alone.
        /// </summary>
        internal bool IsVolatile { get; set; } = false;

        /// <summary>
        /// Shards that must be safe: as the layout says, and all of them when they replace others.
        /// </summary>
        internal int Needed => IsReplacement ? Layout.ShardCount : Layout.MinWriteShards;

        internal SystemExtent? System { get; set; } = null;

        /// <summary>
        /// Waits before bytes are sent on, to keep background work slow. Null: no limit.
        /// </summary>
        internal ByteRateLimiter? Limiter { get; set; } = null;
    }
}
