namespace PepperX.StorageNode.Core.Models
{
    using System;
    using System.IO;

    /// <summary>
    /// Everything about a shard except its body. Immutable.
    /// </summary>
    public sealed class ShardDescription
    {
        /// <summary>
        /// Head.
        /// </summary>
        public ShardHead Head { get; }

        /// <summary>
        /// Trailer, as UTF-8 JSON. See <see cref="ReadTrailer"/>.
        /// </summary>
        public ReadOnlyMemory<byte> TrailerJson { get; }

        /// <summary>
        /// Volume the shard is on.
        /// </summary>
        public string VolumeId { get; }

        /// <summary>
        /// Size of the body, in bytes.
        /// </summary>
        public long BodyBytes { get; }

        /// <summary>
        /// SHA-256 of the body, lowercase hexadecimal.
        /// </summary>
        public string BodySha256 { get; }

        /// <summary>
        /// Instantiate the description.
        /// </summary>
        /// <param name="head">Head.</param>
        /// <param name="trailerJson">Trailer, as UTF-8 JSON.</param>
        /// <param name="volumeId">Volume.</param>
        /// <param name="bodyBytes">Size of the body.</param>
        /// <param name="bodySha256">SHA-256 of the body, lowercase hexadecimal.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ShardDescription(ShardHead head, ReadOnlyMemory<byte> trailerJson, string volumeId, long bodyBytes, string bodySha256)
        {
            Head = head ?? throw new ArgumentNullException(nameof(head));
            TrailerJson = trailerJson;
            VolumeId = volumeId ?? throw new ArgumentNullException(nameof(volumeId));
            BodyBytes = bodyBytes;
            BodySha256 = bodySha256 ?? throw new ArgumentNullException(nameof(bodySha256));
        }

        /// <summary>
        /// Parse the trailer.
        /// </summary>
        /// <returns>Trailer.</returns>
        /// <exception cref="InvalidDataException">The trailer is malformed.</exception>
        public ShardTrailer ReadTrailer()
        {
            return StorageNodeJson.Deserialize<ShardTrailer>(TrailerJson.Span);
        }
    }
}
