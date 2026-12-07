namespace PepperX.Core.DataTypes
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// The compact binary encoding of a structured value: the payload of a PXE1 version 2 extent file
    /// (snapshots in Durable mode, persistence of record). Members are written in the envelope's order, with
    /// lengths as 7-bit varints and fixed-width integers and doubles little-endian. Unlike the JSON envelope, a
    /// stream keeps its pending entries, entries-added counter, and greatest deleted id, so rehydration loses
    /// nothing.
    /// <para>
    /// Layout: <c>"PXV" 0x01</c> (codec version 1), the <see cref="ValueTypeEnum"/> as one byte, the member count as
    /// a varint, then the members; a stream follows its entries with its counters and groups.
    /// </para>
    /// <para>
    /// Codec version 2 (<c>"PXV" 0x02</c>) is written only for a set with member expiries (D36): each member is
    /// followed by a flag byte and, when the flag is 1, its expiry as Unix milliseconds, as hash fields are. Every
    /// other value is still written as version 1, and both versions decode.
    /// </para>
    /// </summary>
    public static class ValueSnapshotCodec
    {
        #region Private-Members

        private static readonly byte[] _Magic = new byte[] { (byte)'P', (byte)'X', (byte)'V', 0x01 };
        private static readonly byte _SetExpiryVersion = 0x02;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Encode a structured value.
        /// </summary>
        /// <param name="envelope">Complete value (all members).</param>
        /// <param name="destination">Destination stream.</param>
        public static void Encode(ValueEnvelope envelope, Stream destination)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            if (destination == null) throw new ArgumentNullException(nameof(destination));

            using (BinaryWriter w = new BinaryWriter(destination, Encoding.UTF8, leaveOpen: true))
            {
                SetEnvelope? expiringSet = envelope as SetEnvelope;
                bool setExpiries = expiringSet != null && expiringSet.MemberExpiries.Count > 0;
                w.Write(_Magic, 0, 3);
                w.Write(setExpiries ? _SetExpiryVersion : _Magic[3]);
                w.Write((byte)envelope.ValueType);
                switch (envelope)
                {
                    case HashEnvelope h:
                        w.Write7BitEncodedInt64(h.Fields.Count);
                        foreach (HashFieldEntry f in h.Fields)
                        {
                            WriteBytes(w, f.Field);
                            WriteBytes(w, f.Value);
                            if (f.ExpiresUtc.HasValue)
                            {
                                w.Write((byte)1);
                                w.Write(new DateTimeOffset(f.ExpiresUtc.Value).ToUnixTimeMilliseconds());
                            }
                            else
                            {
                                w.Write((byte)0);
                            }
                        }
                        break;
                    case ListEnvelope l:
                        w.Write7BitEncodedInt64(l.Elements.Count);
                        foreach (byte[] e in l.Elements) WriteBytes(w, e);
                        break;
                    case SetEnvelope s:
                        w.Write7BitEncodedInt64(s.Members.Count);
                        if (!setExpiries)
                        {
                            foreach (byte[] m in s.Members) WriteBytes(w, m);
                            break;
                        }
                        Dictionary<byte[], DateTime> expiries = s.ExpiryIndex();
                        foreach (byte[] m in s.Members)
                        {
                            WriteBytes(w, m);
                            DateTime at;
                            if (expiries.TryGetValue(m, out at))
                            {
                                w.Write((byte)1);
                                w.Write(new DateTimeOffset(at).ToUnixTimeMilliseconds());
                            }
                            else
                            {
                                w.Write((byte)0);
                            }
                        }
                        break;
                    case SortedSetEnvelope z:
                        w.Write7BitEncodedInt64(z.Entries.Count);
                        foreach (SortedSetEntry e in z.Entries)
                        {
                            WriteBytes(w, e.Member);
                            w.Write(e.Score);
                        }
                        break;
                    case StreamEnvelope x:
                        EncodeStream(w, x);
                        break;
                    case PepperX.Core.DataTypes.Vectors.VectorSetEnvelope v:
                        PepperX.Core.DataTypes.Vectors.VectorSetSnapshotCodec.Encode(w, v);
                        break;
                    case JsonEnvelope j:
                        w.Write7BitEncodedInt64(1);
                        WriteBytes(w, j.Document);
                        break;
                    case PepperX.Core.DataTypes.Probabilistic.SketchEnvelope k:
                        w.Write7BitEncodedInt64(1);
                        WriteBytes(w, PepperX.Core.DataTypes.Probabilistic.SketchEnvelopeCodec.EncodeSnapshot(k));
                        break;
                    case TimeSeriesEnvelope ts:
                        TimeSeriesEnvelopeCodec.EncodeSnapshot(w, ts);
                        break;
                    default:
                        throw new NotSupportedException("No snapshot encoding for " + envelope.ValueType + ".");
                }
            }
        }

        /// <summary>
        /// Encode to a byte array.
        /// </summary>
        /// <param name="envelope">Complete value.</param>
        /// <returns>Encoded bytes.</returns>
        public static byte[] Encode(ValueEnvelope envelope)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                Encode(envelope, ms);
                return ms.ToArray();
            }
        }

        /// <summary>
        /// Decode a structured value.
        /// </summary>
        /// <param name="source">Source stream, positioned at the encoding.</param>
        /// <returns>Envelope with every member, <see cref="ValueEnvelope.Count"/> set.</returns>
        /// <exception cref="ExtentCorruptException">The bytes are not a valid encoding.</exception>
        public static ValueEnvelope Decode(Stream source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            try
            {
                using (BinaryReader r = new BinaryReader(source, Encoding.UTF8, leaveOpen: true))
                {
                    byte[] magic = r.ReadBytes(4);
                    if (magic.Length != 4 || magic[0] != _Magic[0] || magic[1] != _Magic[1] || magic[2] != _Magic[2])
                    {
                        throw new ExtentCorruptException("Not a PepperX value snapshot.");
                    }
                    if (magic[3] != _Magic[3] && magic[3] != _SetExpiryVersion) throw new ExtentCorruptException("Unsupported value snapshot codec version " + magic[3] + ".");
                    bool memberExpiries = magic[3] == _SetExpiryVersion;

                    ValueTypeEnum type = (ValueTypeEnum)r.ReadByte();
                    if (memberExpiries && type != ValueTypeEnum.Set) throw new ExtentCorruptException("Value snapshot codec version 2 holds only sets.");
                    long count = r.Read7BitEncodedInt64();
                    if (count < 0) throw new ExtentCorruptException("Negative member count in value snapshot.");
                    ValueEnvelope result;
                    switch (type)
                    {
                        case ValueTypeEnum.Hash:
                            HashEnvelope h = new HashEnvelope { Fields = new List<HashFieldEntry>(Capacity(count)) };
                            for (long i = 0; i < count; i++)
                            {
                                byte[] field = ReadBytes(r);
                                byte[] value = ReadBytes(r);
                                DateTime? exp = null;
                                byte flag = r.ReadByte();
                                if (flag == 1) exp = DateTimeOffset.FromUnixTimeMilliseconds(r.ReadInt64()).UtcDateTime;
                                else if (flag != 0) throw new ExtentCorruptException("Invalid field expiry flag in value snapshot.");
                                h.Fields.Add(new HashFieldEntry(field, value, exp));
                            }
                            result = h;
                            break;
                        case ValueTypeEnum.List:
                            ListEnvelope l = new ListEnvelope { Elements = new List<byte[]>(Capacity(count)) };
                            for (long i = 0; i < count; i++) l.Elements.Add(ReadBytes(r));
                            result = l;
                            break;
                        case ValueTypeEnum.Set:
                            SetEnvelope s = new SetEnvelope { Members = new List<byte[]>(Capacity(count)) };
                            for (long i = 0; i < count; i++)
                            {
                                byte[] member = ReadBytes(r);
                                s.Members.Add(member);
                                if (!memberExpiries) continue;
                                byte flag = r.ReadByte();
                                if (flag == 1) s.MemberExpiries.Add(new SetMemberExpiry(member, DateTimeOffset.FromUnixTimeMilliseconds(r.ReadInt64()).UtcDateTime));
                                else if (flag != 0) throw new ExtentCorruptException("Invalid member expiry flag in value snapshot.");
                            }
                            result = s;
                            break;
                        case ValueTypeEnum.SortedSet:
                            SortedSetEnvelope z = new SortedSetEnvelope { Entries = new List<SortedSetEntry>(Capacity(count)) };
                            for (long i = 0; i < count; i++)
                            {
                                byte[] member = ReadBytes(r);
                                double score = r.ReadDouble();
                                if (Double.IsNaN(score)) throw new ExtentCorruptException("NaN score in value snapshot.");
                                z.Entries.Add(new SortedSetEntry(member, score));
                            }
                            result = z;
                            break;
                        case ValueTypeEnum.Stream:
                            result = DecodeStream(r, count);
                            break;
                        case ValueTypeEnum.VectorSet:
                            result = PepperX.Core.DataTypes.Vectors.VectorSetSnapshotCodec.Decode(r, count);
                            break;
                        case ValueTypeEnum.Json:
                            if (count != 1) throw new ExtentCorruptException("A JSON snapshot holds one document.");
                            result = new JsonEnvelope { Document = ReadBytes(r) };
                            break;
                        case ValueTypeEnum.BloomFilter:
                        case ValueTypeEnum.CuckooFilter:
                        case ValueTypeEnum.CountMinSketch:
                        case ValueTypeEnum.TopK:
                        case ValueTypeEnum.TDigest:
                            if (count != 1) throw new ExtentCorruptException("A sketch snapshot holds one sketch.");
                            return PepperX.Core.DataTypes.Probabilistic.SketchEnvelopeCodec.DecodeSnapshot(type, ReadBytes(r));
                        case ValueTypeEnum.TimeSeries:
                            result = TimeSeriesEnvelopeCodec.DecodeSnapshot(r, count);
                            break;
                        default:
                            throw new ExtentCorruptException("Unsupported value type " + (int)type + " in value snapshot.");
                    }
                    result.Count = result.PresentCount();
                    return result;
                }
            }
            catch (EndOfStreamException e)
            {
                throw new ExtentCorruptException("Value snapshot is truncated.", e);
            }
            catch (FormatException e)
            {
                throw new ExtentCorruptException("Value snapshot has an invalid length.", e);
            }
        }

        /// <summary>
        /// Decode from bytes.
        /// </summary>
        /// <param name="data">Encoded bytes.</param>
        /// <returns>Envelope.</returns>
        public static ValueEnvelope Decode(byte[] data)
        {
            using (MemoryStream ms = new MemoryStream(data ?? throw new ArgumentNullException(nameof(data)), false))
            {
                ValueEnvelope result = Decode(ms);
                if (ms.Position != ms.Length) throw new ExtentCorruptException("Value snapshot has trailing bytes.");
                return result;
            }
        }

        #endregion

        #region Private-Methods

        private static void EncodeStream(BinaryWriter w, StreamEnvelope x)
        {
            w.Write7BitEncodedInt64(x.Entries.Count);
            foreach (StreamEntry e in x.Entries)
            {
                WriteId(w, e.Id);
                w.Write7BitEncodedInt64(e.Fields.Count);
                foreach (byte[] f in e.Fields) WriteBytes(w, f);
            }
            WriteId(w, x.LastId);
            w.Write(x.EntriesAdded);
            WriteId(w, x.MaxDeletedId);
            w.Write7BitEncodedInt64(x.Groups.Count);
            foreach (StreamGroupSnapshot g in x.Groups)
            {
                WriteBytes(w, g.Name);
                WriteId(w, g.LastDeliveredId);
                w.Write(g.EntriesRead.HasValue);
                w.Write(g.EntriesRead ?? 0);
                w.Write7BitEncodedInt64(g.Consumers.Count);
                foreach (byte[] c in g.Consumers) WriteBytes(w, c);
                w.Write7BitEncodedInt64(g.PendingEntries.Count);
                foreach (StreamPendingEntry p in g.PendingEntries)
                {
                    WriteId(w, p.Id);
                    WriteBytes(w, p.Consumer);
                    w.Write(p.DeliveredUnixMs);
                    w.Write(p.DeliveryCount);
                }
            }
        }

        private static StreamEnvelope DecodeStream(BinaryReader r, long count)
        {
            StreamEnvelope x = new StreamEnvelope { Entries = new List<StreamEntry>(Capacity(count)) };
            for (long i = 0; i < count; i++)
            {
                StreamId id = ReadId(r);
                long n = r.Read7BitEncodedInt64();
                if (n <= 0 || n % 2 != 0 || n > Int32.MaxValue) throw new ExtentCorruptException("Invalid stream entry field count in value snapshot.");
                byte[][] fields = new byte[n][];
                for (long k = 0; k < n; k++) fields[k] = ReadBytes(r);
                x.Entries.Add(new StreamEntry(id, fields));
            }
            x.LastId = ReadId(r);
            x.EntriesAdded = r.ReadInt64();
            x.MaxDeletedId = ReadId(r);
            long groups = r.Read7BitEncodedInt64();
            for (long g = 0; g < groups; g++)
            {
                StreamGroupSnapshot snap = new StreamGroupSnapshot();
                snap.Name = ReadBytes(r);
                snap.LastDeliveredId = ReadId(r);
                bool hasRead = r.ReadBoolean();
                long read = r.ReadInt64();
                snap.EntriesRead = hasRead ? read : (long?)null;
                long consumers = r.Read7BitEncodedInt64();
                for (long c = 0; c < consumers; c++) snap.Consumers.Add(ReadBytes(r));
                long pending = r.Read7BitEncodedInt64();
                for (long p = 0; p < pending; p++)
                {
                    snap.PendingEntries.Add(new StreamPendingEntry
                    {
                        Id = ReadId(r),
                        Consumer = ReadBytes(r),
                        DeliveredUnixMs = r.ReadInt64(),
                        DeliveryCount = r.ReadInt64()
                    });
                }
                snap.Pending = snap.PendingEntries.Count;
                x.Groups.Add(snap);
            }
            return x;
        }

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
            if (b.Length != len) throw new EndOfStreamException();
            return b;
        }

        private static void WriteId(BinaryWriter w, StreamId id)
        {
            w.Write(id.Ms);
            w.Write(id.Seq);
        }

        private static StreamId ReadId(BinaryReader r)
        {
            ulong ms = r.ReadUInt64();
            ulong seq = r.ReadUInt64();
            return new StreamId(ms, seq);
        }

        private static int Capacity(long count)
        {
            return (int)Math.Min(count, 1 << 20);
        }

        #endregion
    }
}
