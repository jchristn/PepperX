namespace PepperX.Core.S3
{
    /// <summary>
    /// The Amazon S3 flexible checksum algorithms (<c>x-amz-checksum-algorithm</c>,
    /// <c>x-amz-checksum-&lt;algorithm&gt;</c>). <see cref="S3ChecksumAlgorithm"/> names, parses, and computes them.
    /// </summary>
    public enum S3ChecksumAlgorithmEnum
    {
        /// <summary>No checksum. The default value; not an algorithm a hasher can be created for.</summary>
        None = 0,

        /// <summary>CRC-32 (IEEE 802.3, as zlib computes it), 4 bytes.</summary>
        Crc32 = 1,

        /// <summary>CRC-32C (Castagnoli), 4 bytes.</summary>
        Crc32c = 2,

        /// <summary>CRC-64/NVME, 8 bytes. The algorithm Amazon S3 computes when an upload carries no checksum.</summary>
        Crc64Nvme = 3,

        /// <summary>SHA-1, 20 bytes.</summary>
        Sha1 = 4,

        /// <summary>SHA-256, 32 bytes.</summary>
        Sha256 = 5
    }
}
