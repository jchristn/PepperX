namespace PepperX.Core.Enums
{
    /// <summary>
    /// The algorithm of an object's stored checksum, as Amazon S3 names its flexible checksums
    /// (<c>x-amz-checksum-crc32</c>, <c>-crc32c</c>, <c>-crc64nvme</c>, <c>-sha1</c>, <c>-sha256</c>). Persisted by
    /// name; new members are appended.
    /// </summary>
    public enum ChecksumAlgorithmEnum
    {
        /// <summary>
        /// CRC-32 (IEEE 802.3), base64 of the 4-byte big-endian value.
        /// </summary>
        Crc32,

        /// <summary>
        /// CRC-32C (Castagnoli), base64 of the 4-byte big-endian value.
        /// </summary>
        Crc32c,

        /// <summary>
        /// CRC-64/NVME, base64 of the 8-byte big-endian value. Amazon S3's default since December 2024 (D6).
        /// </summary>
        Crc64Nvme,

        /// <summary>
        /// SHA-1, base64 of the 20-byte digest.
        /// </summary>
        Sha1,

        /// <summary>
        /// SHA-256, base64 of the 32-byte digest.
        /// </summary>
        Sha256
    }
}
