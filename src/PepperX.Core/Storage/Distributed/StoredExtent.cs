namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// The shards of one extent that readers use. It never changes: repair makes a newer one.
    /// </summary>
    public sealed class StoredExtent
    {
        /// <summary>
        /// Extent.
        /// </summary>
        public string ExtentId { get; }

        /// <summary>
        /// Layout.
        /// </summary>
        public ShardLayout Layout { get; }

        /// <summary>
        /// Size of the extent.
        /// </summary>
        public long SizeBytes { get; }

        /// <summary>
        /// SHA-256 of the extent, hexadecimal.
        /// </summary>
        public string Sha256 { get; }

        /// <summary>
        /// The current row of each shard index. Null where there is none.
        /// </summary>
        public IReadOnlyList<ExtentShard?> Shards { get; }

        /// <summary>
        /// Instantiate the extent.
        /// </summary>
        /// <param name="extentId">Extent.</param>
        /// <param name="layout">Layout.</param>
        /// <param name="sizeBytes">Size.</param>
        /// <param name="sha256">SHA-256, hexadecimal.</param>
        /// <param name="shards">Shards by index.</param>
        public StoredExtent(string extentId, ShardLayout layout, long sizeBytes, string sha256, IReadOnlyList<ExtentShard?> shards)
        {
            ExtentId = extentId ?? throw new ArgumentNullException(nameof(extentId));
            Layout = layout ?? throw new ArgumentNullException(nameof(layout));
            SizeBytes = sizeBytes;
            Sha256 = sha256 ?? throw new ArgumentNullException(nameof(sha256));
            Shards = shards ?? throw new ArgumentNullException(nameof(shards));
        }

        /// <summary>
        /// Choose the current rows among all rows of one extent.
        /// </summary>
        /// <param name="rows">Rows.</param>
        /// <returns>Extent, or null when nothing of it was ever confirmed.</returns>
        public static StoredExtent? FromRows(IEnumerable<ExtentShard> rows)
        {
            ArgumentNullException.ThrowIfNull(rows);
            List<ExtentShard> current = new List<ExtentShard>();
            foreach (ExtentShard row in rows)
            {
                if (row.State == ShardStateEnum.Durable || row.State == ShardStateEnum.Missing || row.State == ShardStateEnum.Corrupt) current.Add(row);
            }
            if (current.Count == 0) return null;
            ExtentShard newest = current[0];
            foreach (ExtentShard row in current)
            {
                if (row.Layout.LayoutVersion > newest.Layout.LayoutVersion) newest = row;
            }
            ExtentShard?[] shards = new ExtentShard?[newest.Layout.ShardCount];
            foreach (ExtentShard row in current)
            {
                if (row.Layout.LayoutVersion != newest.Layout.LayoutVersion || row.ShardIndex >= shards.Length) continue;
                ExtentShard? other = shards[row.ShardIndex];
                if (other == null || row.Generation > other.Generation) shards[row.ShardIndex] = row;
            }
            return new StoredExtent(newest.ExtentId, newest.Layout, newest.ExtentSizeBytes, newest.ExtentSha256 ?? String.Empty, shards);
        }
    }
}
