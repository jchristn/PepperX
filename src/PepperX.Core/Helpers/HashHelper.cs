namespace PepperX.Core.Helpers
{
    using System;
    using System.Buffers;
    using System.IO;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Streaming hash utilities (SHA-256 and MD5). All members are thread-safe; each call uses its own
    /// hash instances and buffers.
    /// </summary>
    public static class HashHelper
    {
        #region Private-Members

        // S31.2: the copy runs on two alternating buffers. MD5, the slowest of the work per byte (about 830 MiB/s on
        // the S27 host, against 3,100 MiB/s for SHA-256), runs on a pool thread over one buffer while this thread hashes
        // SHA-256 over it, writes it, and reads the next one into the other buffer. A buffer is only refilled after its
        // MD5 finished, and each MD5 step starts after the previous one, so both digests see the bytes in order and
        // equal a sequential pass. Reads shorter than _ParallelBytes (a small object, the tail of a large one) are
        // hashed inline: handing them to the pool costs more than it saves.
        private const int _PipelineBufferBytes = 512 * 1024;
        private const int _ParallelBytes = 64 * 1024;

        #endregion

        #region Public-Methods

        /// <summary>
        /// The SHA-256 and MD5 of bytes held in memory.
        /// </summary>
        /// <param name="data">Bytes.</param>
        /// <returns>Lowercase hex digests and the byte count.</returns>
        public static HashResult Hash(ReadOnlySpan<byte> data)
        {
            return new HashResult(ToHex(SHA256.HashData(data)), ToHex(MD5.HashData(data)), data.Length);
        }

        /// <summary>
        /// Copy <paramref name="source"/> to <paramref name="destination"/> while computing the SHA-256 and MD5 of the
        /// bytes copied. MD5 runs on a pool thread alongside the SHA-256, the write, and the next read, over the same
        /// bytes in the same order, so the digests equal those of a sequential pass. The streams are not disposed by this
        /// method.
        /// </summary>
        /// <param name="source">Source stream to read to end.</param>
        /// <param name="destination">Destination stream to write the copied bytes to.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Lowercase hex SHA-256 and MD5 of the copied bytes, and the total byte count.</returns>
        /// <exception cref="ArgumentNullException">A stream argument is null.</exception>
        public static async Task<HashResult> CopyAndHashAsync(Stream source, Stream destination, CancellationToken token = default)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (destination == null) throw new ArgumentNullException(nameof(destination));

            byte[] first = ArrayPool<byte>.Shared.Rent(_PipelineBufferBytes);
            byte[] second = ArrayPool<byte>.Shared.Rent(_PipelineBufferBytes);
            Task md5Pending = Task.CompletedTask;
            using (IncrementalHash sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            using (IncrementalHash md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5))
            {
                try
                {
                    byte[] current = first;
                    long total = 0;
                    while (true)
                    {
                        int filled = await FillAsync(source, current, _PipelineBufferBytes, token).ConfigureAwait(false);
                        if (filled == 0) break;
                        token.ThrowIfCancellationRequested();

                        // The previous buffer's MD5 must finish before this one's starts (order) and before that buffer is
                        // refilled on the next turn.
                        await md5Pending.ConfigureAwait(false);
                        if (filled < _ParallelBytes)
                        {
                            md5.AppendData(current, 0, filled);
                            md5Pending = Task.CompletedTask;
                        }
                        else
                        {
                            byte[] block = current;
                            int count = filled;
                            md5Pending = Task.Run(() => md5.AppendData(block, 0, count));
                        }

                        sha.AppendData(current, 0, filled);
                        await destination.WriteAsync(current.AsMemory(0, filled), token).ConfigureAwait(false);
                        total += filled;
                        if (filled < _PipelineBufferBytes) break;
                        current = ReferenceEquals(current, first) ? second : first;
                    }

                    await md5Pending.ConfigureAwait(false);
                    return new HashResult(ToHex(sha.GetHashAndReset()), ToHex(md5.GetHashAndReset()), total);
                }
                finally
                {
                    // Never return a buffer, or dispose the MD5, while a pool thread still reads it.
                    try
                    {
                        await md5Pending.ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        // Already surfaced, or superseded by the exception leaving the try block.
                    }

                    ArrayPool<byte>.Shared.Return(first);
                    ArrayPool<byte>.Shared.Return(second);
                }
            }
        }

        /// <summary>
        /// Compute the lowercase hex SHA-256 of a byte array.
        /// </summary>
        /// <param name="data">Data to hash.</param>
        /// <returns>Lowercase hex SHA-256.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="data"/> is null.</exception>
        public static string HashBytes(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            return ToHex(SHA256.HashData(data));
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Read until <paramref name="count"/> bytes are in <paramref name="buffer"/> or the source ends.
        /// </summary>
        private static async Task<int> FillAsync(Stream source, byte[] buffer, int count, CancellationToken token)
        {
            int filled = 0;
            while (filled < count)
            {
                int read = await source.ReadAsync(buffer.AsMemory(filled, count - filled), token).ConfigureAwait(false);
                if (read == 0) break;
                filled += read;
            }

            return filled;
        }

        private static string ToHex(byte[] hash)
        {
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        #endregion
    }
}
