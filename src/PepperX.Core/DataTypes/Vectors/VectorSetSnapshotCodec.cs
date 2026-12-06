namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// The vector set body of <see cref="ValueSnapshotCodec"/>: the stored (quantized) form of every element, so a
    /// snapshot restores vectors, norms, node ids, and attributes exactly.
    /// <para>
    /// Layout after the type byte: element count (varint), dimension (varint), quantization (byte), M (varint),
    /// projection input dimension (varint, 0 for none), then per element: element (varint length + bytes), node id
    /// (varint), L2 and range (float32 little-endian), quantized vector (varint length + bytes), and attributes
    /// (byte 0 for none, or 1 followed by varint length + bytes).
    /// </para>
    /// </summary>
    public static class VectorSetSnapshotCodec
    {
        #region Public-Methods

        /// <summary>
        /// Write the body (from the member count on).
        /// </summary>
        /// <param name="w">Writer.</param>
        /// <param name="envelope">Envelope; entries without a stored form are quantized here.</param>
        public static void Encode(BinaryWriter w, VectorSetEnvelope envelope)
        {
            if (w == null) throw new ArgumentNullException(nameof(w));
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            w.Write7BitEncodedInt64(envelope.Entries.Count);
            w.Write7BitEncodedInt64(envelope.Dimensions);
            w.Write((byte)envelope.Quantization);
            w.Write7BitEncodedInt64(envelope.M);
            w.Write7BitEncodedInt64(envelope.ProjectionInputDimension);
            foreach (VectorSetEntry e in envelope.Entries)
            {
                byte[] quants;
                float l2;
                float range;
                if (e.Quants != null)
                {
                    quants = e.Quants;
                    l2 = e.L2;
                    range = e.Range;
                }
                else
                {
                    float[] normalized = (float[])e.Vector.Clone();
                    l2 = VectorQuantizer.Normalize(normalized);
                    quants = VectorQuantizer.Quantize(envelope.Quantization, normalized, out range);
                }
                WriteBytes(w, e.Element);
                w.Write7BitEncodedInt64((long)e.NodeId);
                w.Write(l2);
                w.Write(range);
                WriteBytes(w, quants);
                if (e.Attributes == null)
                {
                    w.Write((byte)0);
                }
                else
                {
                    w.Write((byte)1);
                    WriteBytes(w, e.Attributes);
                }
            }
        }

        /// <summary>
        /// Read the body (after the member count).
        /// </summary>
        /// <param name="r">Reader.</param>
        /// <param name="count">Member count already read.</param>
        /// <returns>Envelope with stored forms and reported vectors.</returns>
        public static VectorSetEnvelope Decode(BinaryReader r, long count)
        {
            if (r == null) throw new ArgumentNullException(nameof(r));
            VectorSetEnvelope envelope = new VectorSetEnvelope();
            long dim = r.Read7BitEncodedInt64();
            if (dim < 1 || dim > VectorSetCommandParser.MaxDimension) throw new ExtentCorruptException("Invalid vector set dimension in value snapshot.");
            envelope.Dimensions = (int)dim;
            byte q = r.ReadByte();
            if (q > (byte)VectorQuantizationEnum.Bin) throw new ExtentCorruptException("Invalid vector set quantization in value snapshot.");
            envelope.Quantization = (VectorQuantizationEnum)q;
            long m = r.Read7BitEncodedInt64();
            if (m < HnswGraph.MinM || m > HnswGraph.MaxM) throw new ExtentCorruptException("Invalid vector set M in value snapshot.");
            envelope.M = (int)m;
            long projection = r.Read7BitEncodedInt64();
            if (projection < 0 || projection > VectorSetCommandParser.MaxDimension) throw new ExtentCorruptException("Invalid vector set projection in value snapshot.");
            envelope.ProjectionInputDimension = (int)projection;
            int quantBytes = VectorQuantizer.QuantBytes(envelope.Quantization, envelope.Dimensions);

            envelope.Entries = new List<VectorSetEntry>((int)Math.Min(count, 1 << 16));
            for (long i = 0; i < count; i++)
            {
                VectorSetEntry e = new VectorSetEntry();
                e.Element = ReadBytes(r);
                e.NodeId = (ulong)r.Read7BitEncodedInt64();
                e.L2 = r.ReadSingle();
                e.Range = r.ReadSingle();
                e.Quants = ReadBytes(r);
                if (e.Quants.Length != quantBytes) throw new ExtentCorruptException("Vector length does not match the set's dimension in value snapshot.");
                byte hasAttributes = r.ReadByte();
                if (hasAttributes == 1) e.Attributes = ReadBytes(r);
                else if (hasAttributes != 0) throw new ExtentCorruptException("Invalid attribute flag in value snapshot.");
                e.Vector = VectorQuantizer.Dequantize(envelope.Quantization, envelope.Dimensions, e.Quants, e.L2, e.Range);
                envelope.Entries.Add(e);
            }
            envelope.Count = envelope.Entries.Count;
            return envelope;
        }

        #endregion

        #region Private-Methods

        private static void WriteBytes(BinaryWriter w, byte[] b)
        {
            w.Write7BitEncodedInt64(b.Length);
            w.Write(b);
        }

        private static byte[] ReadBytes(BinaryReader r)
        {
            long len = r.Read7BitEncodedInt64();
            if (len < 0 || len > Int32.MaxValue) throw new ExtentCorruptException("Invalid length in value snapshot.");
            byte[] b = r.ReadBytes((int)len);
            if (b.Length != len) throw new ExtentCorruptException("Truncated value snapshot.");
            return b;
        }

        #endregion
    }
}
