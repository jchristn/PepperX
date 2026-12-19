namespace PepperX.StorageNode.Core.Format
{
    using System;
    using System.Buffers.Binary;
    using System.Numerics;

    /// <summary>
    /// CRC-32C (Castagnoli), with the processor's instruction where it has one.
    /// </summary>
    public static class Crc32C
    {
        /// <summary>
        /// CRC-32C of some bytes.
        /// </summary>
        /// <param name="data">Data.</param>
        /// <returns>CRC.</returns>
        public static uint Compute(ReadOnlySpan<byte> data)
        {
            return Append(0, data);
        }

        /// <summary>
        /// CRC-32C of bytes that follow others.
        /// </summary>
        /// <param name="crc">CRC of what came before. 0 for nothing.</param>
        /// <param name="data">Data.</param>
        /// <returns>CRC of both.</returns>
        public static uint Append(uint crc, ReadOnlySpan<byte> data)
        {
            uint state = ~crc;
            while (data.Length >= 8)
            {
                state = BitOperations.Crc32C(state, BinaryPrimitives.ReadUInt64LittleEndian(data));
                data = data.Slice(8);
            }
            foreach (byte b in data) state = BitOperations.Crc32C(state, b);
            return ~state;
        }
    }
}
