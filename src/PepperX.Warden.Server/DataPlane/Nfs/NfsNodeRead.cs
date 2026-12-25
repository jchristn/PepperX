namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;

    /// <summary>
    /// Bytes a node answered to a ranged read of a file.
    /// </summary>
    public sealed class NfsNodeRead
    {
        /// <summary>
        /// The bytes. Never null.
        /// </summary>
        public byte[] Data { get; }

        /// <summary>
        /// Whether the read reached the end of the file.
        /// </summary>
        public bool Eof { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="data">Bytes.</param>
        /// <param name="eof">End of file reached.</param>
        public NfsNodeRead(byte[]? data, bool eof)
        {
            Data = data ?? Array.Empty<byte>();
            Eof = eof;
        }
    }
}
