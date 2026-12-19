namespace PepperX.Core.Storage.Distributed
{
    using System;
    using PepperX.Core.Models;
    using PepperX.StorageNode.Core.Enums;

    /// <summary>
    /// Where the bytes of an extent are in its shards. A stripe is one chunk of every data shard, and the parity chunks over them. A
    /// replicated extent is a stripe of one data shard. In the last stripe, parity chunks are as long as the longest data chunk, and
    /// shorter data chunks count as filled with zeros that are not stored. This is part of the stored format.
    /// </summary>
    internal static class StripeMath
    {
        internal static int DataShardsOf(ShardLayout layout)
        {
            return layout.Scheme == ShardSchemeEnum.ErasureCoding ? layout.DataShards : 1;
        }

        internal static long StripeBytesOf(ShardLayout layout)
        {
            return (long)DataShardsOf(layout) * layout.ChunkBytes;
        }

        internal static int StripeCountOf(ShardLayout layout, long extentBytes)
        {
            long stripe = StripeBytesOf(layout);
            return checked((int)((extentBytes + stripe - 1) / stripe));
        }

        /// <summary>
        /// Bytes of a chunk as they are stored.
        /// </summary>
        internal static int ChunkLengthOf(ShardLayout layout, long extentBytes, int stripe, int shardIndex)
        {
            return ChunkLengthOf(layout, Math.Min(StripeBytesOf(layout), extentBytes - stripe * StripeBytesOf(layout)), shardIndex);
        }

        /// <summary>
        /// Bytes of a chunk as they are stored, in a stripe that holds this many bytes of data.
        /// </summary>
        internal static int ChunkLengthOf(ShardLayout layout, long stripeBytes, int shardIndex)
        {
            if (layout.Scheme != ShardSchemeEnum.ErasureCoding) return (int)stripeBytes;
            // Parity is as long as the first data chunk, which is the longest.
            int dataIndex = shardIndex < layout.DataShards ? shardIndex : 0;
            return (int)Math.Clamp(stripeBytes - (long)dataIndex * layout.ChunkBytes, 0, layout.ChunkBytes);
        }

        /// <summary>
        /// Bytes of the body of a shard.
        /// </summary>
        internal static long BodyLengthOf(ShardLayout layout, long extentBytes, int shardIndex)
        {
            int stripes = StripeCountOf(layout, extentBytes);
            return stripes == 0 ? 0 : (stripes - 1L) * layout.ChunkBytes + ChunkLengthOf(layout, extentBytes, stripes - 1, shardIndex);
        }

        /// <summary>
        /// Shards that must be read to have the whole extent.
        /// </summary>
        internal static int ShardsToRead(ShardLayout layout)
        {
            return DataShardsOf(layout);
        }
    }
}
