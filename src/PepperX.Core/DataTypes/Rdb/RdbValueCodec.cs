namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Redis's <c>DUMP</c> payload for one value (D36): the RDB object type byte, the value in its RDB encoding, the
    /// 2-byte little-endian RDB version, and the CRC-64 (Jones) of everything before it, little-endian.
    /// <para>
    /// Decoding accepts every encoding Redis 8.12.1's <c>RESTORE</c> accepts for the core types: strings (verbatim,
    /// integer, and LZF forms) and Roaring bitmaps; lists as plain elements, ziplists, and quicklists of ziplist,
    /// listpack, or plain nodes; sets as hashtables, intsets, listpacks, and the member-expiry forms; sorted sets with
    /// text or binary scores, as ziplists and listpacks; hashes as hashtables, zipmaps, ziplists, listpacks, field
    /// templates, and every field-expiry form; streams versions 1 to 5 with consumer groups, pending entries,
    /// <c>XNACK</c> state, and idempotent producers. Module values are decoded to their annotated items
    /// (<see cref="RdbModuleValue"/>) and, with <see cref="MapModules"/>, to their type's envelope
    /// (<see cref="RdbModuleCodec"/>).
    /// </para>
    /// <para>
    /// Encoding writes what Redis writes for the same value built from scratch, so payloads are byte-identical
    /// wherever Redis's own encoding is deterministic: strings, intsets, listpacks (members in the value's order),
    /// quicklists (nodes split as one <c>RPUSH</c> of every element splits them), sorted sets in either encoding,
    /// field- and member-expiry listpacks, and streams appended in id order. Hashtable encodings (large sets and
    /// hashes) follow Redis's per-process hash seed in Redis, so their member order differs; the payload still
    /// restores to the same value. The thresholds are the Redis defaults and can be changed per instance.
    /// </para>
    /// </summary>
    public sealed class RdbValueCodec
    {
        #region Public-Members

        /// <summary>
        /// An instance with Redis 8.12.1's defaults.
        /// </summary>
        public static RdbValueCodec Default { get; } = new RdbValueCodec();

        /// <summary>
        /// <c>RESTORE</c>'s error for a bad footer.
        /// </summary>
        public static string VersionOrChecksumError => "ERR DUMP payload version or checksum are wrong";

        /// <summary>
        /// <c>RESTORE</c>'s error for a payload that does not load.
        /// </summary>
        public static string BadDataFormatError => "ERR Bad data format";

        /// <summary>
        /// The RDB version written in the footer, and the highest one accepted (Redis 8.12.1: 17).
        /// </summary>
        public int RdbVersion
        {
            get
            {
                return _RdbVersion;
            }
            set
            {
                if (value < 1 || value > 65535) throw new ArgumentOutOfRangeException(nameof(RdbVersion));
                _RdbVersion = value;
            }
        }

        /// <summary>
        /// LZF-compress strings longer than 20 bytes when it saves space (<c>rdbcompression</c>, default true).
        /// </summary>
        public bool Compression { get; set; } = true;

        /// <summary>
        /// Map module values to their type's envelope when decoding (<see cref="RdbModuleCodec.Decode"/>), so a module
        /// value that does not load is <c>ERR Bad data format</c> (default true). When false, module values keep only
        /// their annotated items.
        /// </summary>
        public bool MapModules { get; set; } = true;

        /// <summary>
        /// <c>list-max-listpack-size</c> (default -2: 8 KiB nodes). Negative values -1 to -5 are byte limits of 4 to
        /// 64 KiB; positive values are element counts.
        /// </summary>
        public int ListMaxListpackSize
        {
            get
            {
                return _ListMaxListpackSize;
            }
            set
            {
                if (value == 0) throw new ArgumentOutOfRangeException(nameof(ListMaxListpackSize));
                _ListMaxListpackSize = value;
            }
        }

        /// <summary>
        /// <c>set-max-intset-entries</c> (default 512).
        /// </summary>
        public int SetMaxIntsetEntries
        {
            get
            {
                return _SetMaxIntsetEntries;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(SetMaxIntsetEntries));
                _SetMaxIntsetEntries = value;
            }
        }

        /// <summary>
        /// <c>set-max-listpack-entries</c> (default 128).
        /// </summary>
        public int SetMaxListpackEntries
        {
            get
            {
                return _SetMaxListpackEntries;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(SetMaxListpackEntries));
                _SetMaxListpackEntries = value;
            }
        }

        /// <summary>
        /// <c>set-max-listpack-value</c> (default 64).
        /// </summary>
        public int SetMaxListpackValue
        {
            get
            {
                return _SetMaxListpackValue;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(SetMaxListpackValue));
                _SetMaxListpackValue = value;
            }
        }

        /// <summary>
        /// <c>zset-max-listpack-entries</c> (default 128).
        /// </summary>
        public int ZsetMaxListpackEntries
        {
            get
            {
                return _ZsetMaxListpackEntries;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(ZsetMaxListpackEntries));
                _ZsetMaxListpackEntries = value;
            }
        }

        /// <summary>
        /// <c>zset-max-listpack-value</c> (default 64).
        /// </summary>
        public int ZsetMaxListpackValue
        {
            get
            {
                return _ZsetMaxListpackValue;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(ZsetMaxListpackValue));
                _ZsetMaxListpackValue = value;
            }
        }

        /// <summary>
        /// <c>hash-max-listpack-entries</c> (default 512).
        /// </summary>
        public int HashMaxListpackEntries
        {
            get
            {
                return _HashMaxListpackEntries;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(HashMaxListpackEntries));
                _HashMaxListpackEntries = value;
            }
        }

        /// <summary>
        /// <c>hash-max-listpack-value</c> (default 64).
        /// </summary>
        public int HashMaxListpackValue
        {
            get
            {
                return _HashMaxListpackValue;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(HashMaxListpackValue));
                _HashMaxListpackValue = value;
            }
        }

        /// <summary>
        /// <c>stream-node-max-bytes</c> (default 4096; 0 means 1 GiB).
        /// </summary>
        public long StreamNodeMaxBytes
        {
            get
            {
                return _StreamNodeMaxBytes;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(StreamNodeMaxBytes));
                _StreamNodeMaxBytes = value;
            }
        }

        /// <summary>
        /// <c>stream-node-max-entries</c> (default 100; 0 means no limit).
        /// </summary>
        public long StreamNodeMaxEntries
        {
            get
            {
                return _StreamNodeMaxEntries;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(StreamNodeMaxEntries));
                _StreamNodeMaxEntries = value;
            }
        }

        #endregion

        #region Private-Members

        private static readonly long[] _OptimizationLevel = new long[] { 4096, 8192, 16384, 32768, 65536 };
        private static readonly long _SizeSafetyLimit = 8192;
        private static readonly long _SizeEstimateOverhead = 8;
        private static readonly long _StreamListpackMaxSize = 1L << 30;
        private static readonly long _ExpireTimeMax = (1L << 48) - 1;
        private static readonly string _ModuleCharset = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

        private int _RdbVersion = 17;
        private int _ListMaxListpackSize = -2;
        private int _SetMaxIntsetEntries = 512;
        private int _SetMaxListpackEntries = 128;
        private int _SetMaxListpackValue = 64;
        private int _ZsetMaxListpackEntries = 128;
        private int _ZsetMaxListpackValue = 64;
        private int _HashMaxListpackEntries = 512;
        private int _HashMaxListpackValue = 64;
        private long _StreamNodeMaxBytes = 4096;
        private long _StreamNodeMaxEntries = 100;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Check a payload's footer as <c>RESTORE</c> does (<c>verifyDumpPayload</c>): at least 10 bytes, an RDB
        /// version no higher than <see cref="RdbVersion"/>, and a CRC-64 that matches (a stored CRC of 0 means
        /// "not computed" and is accepted).
        /// </summary>
        /// <param name="payload">Payload.</param>
        /// <param name="version">The payload's RDB version (0 when too short).</param>
        /// <returns>True when valid.</returns>
        public bool VerifyPayload(ReadOnlySpan<byte> payload, out int version)
        {
            version = 0;
            if (payload.Length < 10) return false;
            int footer = payload.Length - 10;
            version = payload[footer] | (payload[footer + 1] << 8);
            if (version > _RdbVersion) return false;
            ulong stored = 0;
            for (int i = 0; i < 8; i++) stored |= (ulong)payload[footer + 2 + i] << (8 * i);
            if (stored == 0) return true;
            ulong crc = Crc64.Compute(payload.Slice(0, payload.Length - 8));
            return crc == stored;
        }

        /// <summary>
        /// Decode a <c>DUMP</c> payload, raising <c>RESTORE</c>'s errors.
        /// </summary>
        /// <param name="payload">Payload.</param>
        /// <returns>Value.</returns>
        /// <exception cref="CommandException"><c>ERR DUMP payload version or checksum are wrong</c> or
        /// <c>ERR Bad data format</c>.</exception>
        public RdbValue Decode(byte[] payload)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            int version;
            if (!VerifyPayload(payload, out version)) throw new CommandException(VersionOrChecksumError);
            try
            {
                return DecodeBody(payload.AsSpan(0, payload.Length - 10).ToArray(), version);
            }
            catch (RdbFormatException)
            {
                throw new CommandException(BadDataFormatError);
            }
        }

        /// <summary>
        /// Decode a payload body (type byte and value, without the footer).
        /// </summary>
        /// <param name="body">Body bytes.</param>
        /// <param name="rdbVersion">The payload's RDB version (14 and 15 allow the compact listpack back-length).</param>
        /// <returns>Value.</returns>
        /// <exception cref="RdbFormatException">The body does not load.</exception>
        public RdbValue DecodeBody(byte[] body, int rdbVersion)
        {
            if (body == null) throw new ArgumentNullException(nameof(body));
            RdbReader r = new RdbReader(body);
            byte type = r.ReadByte();
            if (type == 243) throw new RdbFormatException("Key metadata (module metadata classes) is not supported.");
            bool compact = rdbVersion >= 14 && rdbVersion <= 15;
            RdbObjectTypeEnum t = (RdbObjectTypeEnum)type;
            switch (t)
            {
                case RdbObjectTypeEnum.String:
                    return RdbValue.FromString(r.ReadString());
                case RdbObjectTypeEnum.Bitmap:
                    return DecodeBitmap(r);
                case RdbObjectTypeEnum.List:
                case RdbObjectTypeEnum.ListZiplist:
                case RdbObjectTypeEnum.ListQuicklist:
                case RdbObjectTypeEnum.ListQuicklist2:
                    return DecodeList(r, t, compact);
                case RdbObjectTypeEnum.Set:
                case RdbObjectTypeEnum.SetIntset:
                case RdbObjectTypeEnum.SetListpack:
                case RdbObjectTypeEnum.SetListpackEx:
                case RdbObjectTypeEnum.SetMetadata:
                    return DecodeSet(r, t, compact);
                case RdbObjectTypeEnum.SortedSet:
                case RdbObjectTypeEnum.SortedSet2:
                case RdbObjectTypeEnum.SortedSetZiplist:
                case RdbObjectTypeEnum.SortedSetListpack:
                    return DecodeSortedSet(r, t, compact);
                case RdbObjectTypeEnum.Hash:
                case RdbObjectTypeEnum.HashZipmap:
                case RdbObjectTypeEnum.HashZiplist:
                case RdbObjectTypeEnum.HashListpack:
                case RdbObjectTypeEnum.HashListpackEx:
                case RdbObjectTypeEnum.HashListpackExPreGa:
                case RdbObjectTypeEnum.HashMetadata:
                case RdbObjectTypeEnum.HashMetadataPreGa:
                case RdbObjectTypeEnum.HashTemplateListpack:
                case RdbObjectTypeEnum.HashTemplateArray:
                    return DecodeHash(r, t, compact);
                case RdbObjectTypeEnum.StreamListpacks:
                case RdbObjectTypeEnum.StreamListpacks2:
                case RdbObjectTypeEnum.StreamListpacks3:
                case RdbObjectTypeEnum.StreamListpacks4:
                case RdbObjectTypeEnum.StreamListpacks5:
                    return DecodeStream(r, t, compact);
                case RdbObjectTypeEnum.Module2:
                    {
                        RdbValue module = DecodeModule(r);
                        if (MapModules) module.Envelope = RdbModuleCodec.Decode(module.Module!);
                        return module;
                    }
                default:
                    throw new RdbFormatException("RDB type " + type.ToString(CultureInfo.InvariantCulture) + " cannot be restored.");
            }
        }

        /// <summary>
        /// Encode a value as Redis's <c>DUMP</c> would for the same value and size.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Payload, footer included.</returns>
        public byte[] Encode(RdbValue value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            RdbWriter w = new RdbWriter { Compression = Compression };
            if (value.Module != null)
            {
                EncodeModule(w, value.Module);
            }
            else if (value.Envelope != null && RdbModuleCodec.IsModuleType(value.Envelope.ValueType))
            {
                EncodeModule(w, RdbModuleCodec.Encode(value.Envelope, value.KeyName));
            }
            else if (value.ValueType == ValueTypeEnum.String)
            {
                if (value.StringValue == null) throw new ArgumentException("A string value needs its bytes.", nameof(value));
                w.WriteByte((byte)RdbObjectTypeEnum.String);
                w.WriteString(value.StringValue);
            }
            else
            {
                switch (value.Envelope)
                {
                    case ListEnvelope l:
                        EncodeList(w, l);
                        break;
                    case SetEnvelope s:
                        EncodeSet(w, s, value.SetMemberExpiries.Count > 0 ? value.SetMemberExpiries : EnvelopeExpiries(s));
                        break;
                    case SortedSetEnvelope z:
                        EncodeSortedSet(w, z);
                        break;
                    case HashEnvelope h:
                        EncodeHash(w, h);
                        break;
                    case StreamEnvelope x:
                        EncodeStream(w, x, value.Stream);
                        break;
                    default:
                        throw new ArgumentException("The value has no envelope PepperX can encode.", nameof(value));
                }
            }
            return AppendFooter(w.ToArray());
        }

        /// <summary>
        /// Encode a string value.
        /// </summary>
        /// <param name="value">Bytes.</param>
        /// <returns>Payload.</returns>
        public byte[] EncodeString(byte[] value)
        {
            return Encode(RdbValue.FromString(value));
        }

        /// <summary>
        /// Encode a structured value from its envelope.
        /// </summary>
        /// <param name="envelope">Envelope.</param>
        /// <returns>Payload.</returns>
        public byte[] EncodeEnvelope(ValueEnvelope envelope)
        {
            return Encode(RdbValue.FromEnvelope(envelope));
        }

        /// <summary>
        /// Append the version and CRC-64 footer to a body.
        /// </summary>
        /// <param name="body">Type byte and value.</param>
        /// <returns>Payload.</returns>
        public byte[] AppendFooter(byte[] body)
        {
            if (body == null) throw new ArgumentNullException(nameof(body));
            byte[] payload = new byte[body.Length + 10];
            Buffer.BlockCopy(body, 0, payload, 0, body.Length);
            payload[body.Length] = (byte)(_RdbVersion & 0xff);
            payload[body.Length + 1] = (byte)((_RdbVersion >> 8) & 0xff);
            ulong crc = Crc64.Compute(payload.AsSpan(0, body.Length + 2));
            for (int i = 0; i < 8; i++) payload[body.Length + 2 + i] = (byte)(crc >> (8 * i));
            return payload;
        }

        /// <summary>
        /// Decode a module type id (<c>moduleTypeNameByID</c>): nine characters of 6 bits and a 10-bit encoding version.
        /// </summary>
        /// <param name="id">Module type id.</param>
        /// <param name="encodingVersion">Encoding version.</param>
        /// <returns>Name.</returns>
        public static string DecodeModuleId(ulong id, out int encodingVersion)
        {
            encodingVersion = (int)(id & 1023);
            ulong rest = id >> 10;
            char[] name = new char[9];
            for (int j = 8; j >= 0; j--)
            {
                name[j] = _ModuleCharset[(int)(rest & 63)];
                rest >>= 6;
            }
            return new string(name);
        }

        /// <summary>
        /// Encode a module type id (<c>moduleTypeEncodeId</c>).
        /// </summary>
        /// <param name="name">Nine-character name from Redis's module name character set.</param>
        /// <param name="encodingVersion">Encoding version (0 to 1023).</param>
        /// <returns>Id.</returns>
        public static ulong EncodeModuleId(string name, int encodingVersion)
        {
            if (name == null || name.Length != 9) throw new ArgumentException("A module type name has nine characters.", nameof(name));
            if (encodingVersion < 0 || encodingVersion > 1023) throw new ArgumentOutOfRangeException(nameof(encodingVersion));
            ulong id = 0;
            foreach (char c in name)
            {
                int pos = _ModuleCharset.IndexOf(c);
                if (pos < 0) throw new ArgumentException("Invalid module type name character.", nameof(name));
                id = (id << 6) | (uint)pos;
            }
            return (id << 10) | (uint)encodingVersion;
        }

        #endregion

        #region Private-Methods-Decode

        private static RdbValue DecodeBitmap(RdbReader r)
        {
            ulong byteLength = r.ReadLength();
            byte[] payload = r.ReadString();
            byte[] bytes = RoaringBitmapCodec.DecodePortable64(payload, byteLength);
            RdbValue v = RdbValue.FromString(bytes);
            v.RdbType = RdbObjectTypeEnum.Bitmap;
            return v;
        }

        private static RdbValue DecodeList(RdbReader r, RdbObjectTypeEnum t, bool compact)
        {
            ListEnvelope env = new ListEnvelope();
            if (t == RdbObjectTypeEnum.List)
            {
                int n = r.ReadCount();
                for (int i = 0; i < n; i++) env.Elements.Add(r.ReadString());
            }
            else if (t == RdbObjectTypeEnum.ListZiplist)
            {
                foreach (ListpackEntry e in ZiplistCodec.Decode(r.ReadString())) env.Elements.Add(e.ToBytes());
            }
            else
            {
                int nodes = r.ReadCount();
                for (int i = 0; i < nodes; i++)
                {
                    ulong container = 2;
                    if (t == RdbObjectTypeEnum.ListQuicklist2)
                    {
                        container = r.ReadLength();
                        if (container != 1 && container != 2) throw new RdbFormatException("Quicklist integrity check failed.");
                    }
                    byte[] data = r.ReadString();
                    if (data.Length == 0) throw new RdbFormatException("Empty quicklist node.");
                    if (container == 1)
                    {
                        env.Elements.Add(data);
                        continue;
                    }
                    List<ListpackEntry> entries = t == RdbObjectTypeEnum.ListQuicklist2 ? ListpackCodec.Decode(data, compact) : ZiplistCodec.Decode(data);
                    foreach (ListpackEntry e in entries) env.Elements.Add(e.ToBytes());
                }
            }
            if (env.Elements.Count == 0) throw new RdbFormatException("Empty key.");
            env.Count = env.Elements.Count;
            return new RdbValue { ValueType = ValueTypeEnum.List, RdbType = t, Envelope = env };
        }

        private static RdbValue DecodeSet(RdbReader r, RdbObjectTypeEnum t, bool compact)
        {
            SetEnvelope env = new SetEnvelope();
            RdbValue v = new RdbValue { ValueType = ValueTypeEnum.Set, RdbType = t, Envelope = env };
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            switch (t)
            {
                case RdbObjectTypeEnum.Set:
                    {
                        int n = r.ReadCount();
                        for (int i = 0; i < n; i++) AddMember(env, seen, r.ReadString());
                        break;
                    }
                case RdbObjectTypeEnum.SetIntset:
                    {
                        foreach (long x in IntsetCodec.Decode(r.ReadString())) AddMember(env, seen, Encoding.ASCII.GetBytes(x.ToString(CultureInfo.InvariantCulture)));
                        break;
                    }
                case RdbObjectTypeEnum.SetListpack:
                    {
                        foreach (ListpackEntry e in ListpackCodec.Decode(r.ReadString(), compact)) AddMember(env, seen, e.ToBytes());
                        break;
                    }
                case RdbObjectTypeEnum.SetListpackEx:
                    {
                        r.ReadInt64();
                        List<ListpackEntry> entries = ListpackCodec.Decode(r.ReadString(), compact);
                        if (entries.Count % 2 != 0) throw new RdbFormatException("Set listpack with expirations integrity check failed.");
                        for (int i = 0; i < entries.Count; i += 2)
                        {
                            byte[] m = entries[i].ToBytes();
                            long ttl;
                            if (!entries[i + 1].IsInteger) throw new RdbFormatException("Set member TTL is not an integer.");
                            ttl = entries[i + 1].Integer;
                            if (ttl < 0 || ttl > _ExpireTimeMax) throw new RdbFormatException("Invalid set member TTL.");
                            AddMember(env, seen, m);
                            if (ttl != 0) v.SetMemberExpiries.Add(new RdbSetMemberExpiry(m, ttl));
                        }
                        break;
                    }
                case RdbObjectTypeEnum.SetMetadata:
                    {
                        long minExpire = r.ReadInt64();
                        if (minExpire < 0 || minExpire > _ExpireTimeMax) throw new RdbFormatException("Set read invalid minExpire value.");
                        int n = r.ReadCount();
                        for (int i = 0; i < n; i++)
                        {
                            ulong ttl = r.ReadLength();
                            byte[] m = r.ReadString();
                            AddMember(env, seen, m);
                            if (ttl != 0)
                            {
                                ulong at = ttl + (ulong)minExpire - 1;
                                if (ttl > (ulong)_ExpireTimeMax || at > (ulong)_ExpireTimeMax) throw new RdbFormatException("Set read invalid expireAt time.");
                                v.SetMemberExpiries.Add(new RdbSetMemberExpiry(m, (long)at));
                            }
                        }
                        break;
                    }
            }
            if (env.Members.Count == 0) throw new RdbFormatException("Empty key.");
            foreach (RdbSetMemberExpiry e in v.SetMemberExpiries) env.MemberExpiries.Add(new SetMemberExpiry(e.Member, DateTimeOffset.FromUnixTimeMilliseconds(e.ExpiresUnixMs).UtcDateTime));
            env.Count = env.Members.Count;
            return v;
        }

        private static void AddMember(SetEnvelope env, HashSet<string> seen, byte[] m)
        {
            if (!seen.Add(Convert.ToBase64String(m))) throw new RdbFormatException("Duplicate set members detected.");
            env.Members.Add(m);
        }

        private static RdbValue DecodeSortedSet(RdbReader r, RdbObjectTypeEnum t, bool compact)
        {
            SortedSetEnvelope env = new SortedSetEnvelope();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            if (t == RdbObjectTypeEnum.SortedSet || t == RdbObjectTypeEnum.SortedSet2)
            {
                int n = r.ReadCount();
                for (int i = 0; i < n; i++)
                {
                    byte[] m = r.ReadString();
                    double score = t == RdbObjectTypeEnum.SortedSet2 ? r.ReadBinaryDouble() : r.ReadTextDouble();
                    AddEntry(env, seen, m, score);
                }
            }
            else
            {
                List<ListpackEntry> entries = t == RdbObjectTypeEnum.SortedSetListpack ? ListpackCodec.Decode(r.ReadString(), compact) : ZiplistCodec.Decode(r.ReadString());
                if (entries.Count % 2 != 0) throw new RdbFormatException("Zset listpack integrity check failed.");
                for (int i = 0; i < entries.Count; i += 2)
                {
                    double score;
                    if (entries[i + 1].IsInteger)
                    {
                        score = entries[i + 1].Integer;
                    }
                    else
                    {
                        int consumed;
                        bool erange;
                        byte[] text = entries[i + 1].Bytes!;
                        score = RedisDouble.Strtod(text, out consumed, out erange);
                        if (consumed == 0 && text.Length > 0) throw new RdbFormatException("Invalid sorted set score.");
                    }
                    AddEntry(env, seen, entries[i].ToBytes(), score);
                }
            }
            if (env.Entries.Count == 0) throw new RdbFormatException("Empty key.");
            env.Entries.Sort(SortedSetEntry.Compare);
            env.Count = env.Entries.Count;
            return new RdbValue { ValueType = ValueTypeEnum.SortedSet, RdbType = t, Envelope = env };
        }

        private static void AddEntry(SortedSetEnvelope env, HashSet<string> seen, byte[] m, double score)
        {
            if (Double.IsNaN(score)) throw new RdbFormatException("Zset with NAN score detected.");
            if (!seen.Add(Convert.ToBase64String(m))) throw new RdbFormatException("Duplicate zset fields detected.");
            env.Entries.Add(new SortedSetEntry(m, score));
        }

        private static RdbValue DecodeHash(RdbReader r, RdbObjectTypeEnum t, bool compact)
        {
            HashEnvelope env = new HashEnvelope();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            switch (t)
            {
                case RdbObjectTypeEnum.Hash:
                    {
                        int n = r.ReadCount();
                        for (int i = 0; i < n; i++)
                        {
                            byte[] f = r.ReadString();
                            byte[] val = r.ReadString();
                            AddField(env, seen, f, val, 0);
                        }
                        break;
                    }
                case RdbObjectTypeEnum.HashZipmap:
                    {
                        List<byte[]> items = ZiplistCodec.DecodeZipmap(r.ReadString());
                        for (int i = 0; i + 1 < items.Count; i += 2) AddField(env, seen, items[i], items[i + 1], 0);
                        break;
                    }
                case RdbObjectTypeEnum.HashZiplist:
                case RdbObjectTypeEnum.HashListpack:
                    {
                        List<ListpackEntry> entries = t == RdbObjectTypeEnum.HashListpack ? ListpackCodec.Decode(r.ReadString(), compact) : ZiplistCodec.Decode(r.ReadString());
                        if (entries.Count % 2 != 0) throw new RdbFormatException("Hash listpack integrity check failed.");
                        for (int i = 0; i < entries.Count; i += 2) AddField(env, seen, entries[i].ToBytes(), entries[i + 1].ToBytes(), 0);
                        break;
                    }
                case RdbObjectTypeEnum.HashListpackEx:
                case RdbObjectTypeEnum.HashListpackExPreGa:
                    {
                        if (t == RdbObjectTypeEnum.HashListpackEx) r.ReadInt64();
                        List<ListpackEntry> entries = ListpackCodec.Decode(r.ReadString(), compact);
                        if (entries.Count % 3 != 0) throw new RdbFormatException("Hash listpack integrity check failed.");
                        for (int i = 0; i < entries.Count; i += 3)
                        {
                            if (!entries[i + 2].IsInteger) throw new RdbFormatException("Hash field TTL is not an integer.");
                            long ttl = entries[i + 2].Integer;
                            if (ttl < 0 || ttl > _ExpireTimeMax) throw new RdbFormatException("Invalid hash field TTL.");
                            AddField(env, seen, entries[i].ToBytes(), entries[i + 1].ToBytes(), ttl);
                        }
                        break;
                    }
                case RdbObjectTypeEnum.HashMetadata:
                case RdbObjectTypeEnum.HashMetadataPreGa:
                    {
                        long minExpire = 0;
                        if (t == RdbObjectTypeEnum.HashMetadata) minExpire = r.ReadInt64();
                        int n = r.ReadCount();
                        for (int i = 0; i < n; i++)
                        {
                            ulong ttl = r.ReadLength();
                            ulong at;
                            if (t == RdbObjectTypeEnum.HashMetadata) at = ttl != 0 ? ttl + (ulong)minExpire - 1 : 0;
                            else at = ttl;
                            if (at > (ulong)_ExpireTimeMax) throw new RdbFormatException("invalid expireAt time.");
                            byte[] f = r.ReadString();
                            byte[] val = r.ReadString();
                            AddField(env, seen, f, val, (long)at);
                        }
                        break;
                    }
                case RdbObjectTypeEnum.HashTemplateListpack:
                case RdbObjectTypeEnum.HashTemplateArray:
                    {
                        List<byte[]> fields = ReadTemplateFields(r, compact);
                        List<byte[]> values = new List<byte[]>();
                        if (t == RdbObjectTypeEnum.HashTemplateListpack)
                        {
                            List<ListpackEntry> entries = ListpackCodec.Decode(r.ReadString(), compact);
                            if (entries.Count == 0 || !entries[0].IsInteger) throw new RdbFormatException("template-listpack first entry is not an integer.");
                            if (entries.Count != fields.Count + 1) throw new RdbFormatException("template-listpack entry count mismatch.");
                            for (int i = 1; i < entries.Count; i++) values.Add(entries[i].ToBytes());
                        }
                        else
                        {
                            for (int i = 0; i < fields.Count; i++) values.Add(r.ReadString());
                        }
                        for (int i = 0; i < fields.Count; i++) AddField(env, seen, fields[i], values[i], 0);
                        break;
                    }
            }
            if (env.Fields.Count == 0) throw new RdbFormatException("Empty key.");
            env.Count = env.Fields.Count;
            return new RdbValue { ValueType = ValueTypeEnum.Hash, RdbType = t, Envelope = env };
        }

        private static List<byte[]> ReadTemplateFields(RdbReader r, bool compact)
        {
            ulong fmt = r.ReadLength();
            List<byte[]> fields = new List<byte[]>();
            if (fmt == 0)
            {
                foreach (ListpackEntry e in ListpackCodec.Decode(r.ReadString(), compact)) fields.Add(e.ToBytes());
            }
            else if (fmt == 1)
            {
                int n = r.ReadCount();
                for (int i = 0; i < n; i++) fields.Add(r.ReadString());
            }
            else
            {
                throw new RdbFormatException("unknown template fields format.");
            }
            if (fields.Count == 0) throw new RdbFormatException("template with zero fields.");
            for (int i = 1; i < fields.Count; i++)
            {
                if (ByteOrder.CompareBytes(fields[i - 1], fields[i]) >= 0) throw new RdbFormatException("template fields not strictly sorted.");
            }
            return fields;
        }

        private static void AddField(HashEnvelope env, HashSet<string> seen, byte[] f, byte[] val, long expiresUnixMs)
        {
            if (!seen.Add(Convert.ToBase64String(f))) throw new RdbFormatException("Duplicate hash fields detected.");
            env.Fields.Add(new HashFieldEntry(f, val, expiresUnixMs != 0 ? FromUnixMs(expiresUnixMs) : (DateTime?)null));
        }

        private static DateTime FromUnixMs(long ms)
        {
            if (ms < 0 || ms > 253402300799999L) throw new RdbFormatException("Expiry time out of range.");
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
        }

        private static long ToUnixMs(DateTime utc)
        {
            return new DateTimeOffset(DateTime.SpecifyKind(utc.ToUniversalTime(), DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        }

        private static RdbValue DecodeStream(RdbReader r, RdbObjectTypeEnum t, bool compact)
        {
            int version = t == RdbObjectTypeEnum.StreamListpacks ? 1 : t == RdbObjectTypeEnum.StreamListpacks2 ? 2 : t == RdbObjectTypeEnum.StreamListpacks3 ? 3 : t == RdbObjectTypeEnum.StreamListpacks4 ? 4 : 5;
            StreamEnvelope env = new StreamEnvelope();
            RdbStreamMetadata meta = new RdbStreamMetadata();
            int nodes = r.ReadCount();
            ulong live = 0;
            StreamId previous = StreamId.Min;
            bool any = false;
            for (int n = 0; n < nodes; n++)
            {
                byte[] key = r.ReadString();
                if (key.Length != 16) throw new RdbFormatException("Stream node key entry is not the size of a stream ID.");
                StreamId master = RdbReader.DecodeStreamId(key, 0);
                List<ListpackEntry> lp = ListpackCodec.Decode(r.ReadString(), compact);
                int p = 0;
                long count = StreamInt(lp, ref p);
                long deleted = StreamInt(lp, ref p);
                if (count <= 0) throw new RdbFormatException("Stream listpack bad entry count.");
                long masterFieldCount = StreamInt(lp, ref p);
                if (masterFieldCount < 0 || masterFieldCount > lp.Count) throw new RdbFormatException("Stream listpack integrity check failed.");
                List<byte[]> masterFields = new List<byte[]>();
                for (long i = 0; i < masterFieldCount; i++) masterFields.Add(StreamBytes(lp, ref p));
                if (StreamInt(lp, ref p) != 0) throw new RdbFormatException("Stream master entry terminator missing.");
                long seenLive = 0;
                long seenDeleted = 0;
                while (p < lp.Count)
                {
                    long flags = StreamInt(lp, ref p);
                    long msDiff = StreamInt(lp, ref p);
                    long seqDiff = StreamInt(lp, ref p);
                    StreamId id = new StreamId(unchecked(master.Ms + (ulong)msDiff), unchecked(master.Seq + (ulong)seqDiff));
                    List<byte[]> fields = new List<byte[]>();
                    long numFields;
                    if ((flags & 2) != 0)
                    {
                        numFields = masterFieldCount;
                        for (long i = 0; i < numFields; i++)
                        {
                            fields.Add(masterFields[(int)i]);
                            fields.Add(StreamBytes(lp, ref p));
                        }
                    }
                    else
                    {
                        numFields = StreamInt(lp, ref p);
                        if (numFields < 0 || numFields > lp.Count) throw new RdbFormatException("Stream listpack integrity check failed.");
                        for (long i = 0; i < numFields; i++)
                        {
                            fields.Add(StreamBytes(lp, ref p));
                            fields.Add(StreamBytes(lp, ref p));
                        }
                    }
                    long lpCount = StreamInt(lp, ref p);
                    long expectedCount = (flags & 2) != 0 ? numFields + 3 : numFields * 2 + 4;
                    if (lpCount != expectedCount) throw new RdbFormatException("Stream entry lp-count mismatch.");
                    if ((flags & 1) != 0)
                    {
                        seenDeleted++;
                        continue;
                    }
                    if (numFields == 0) throw new RdbFormatException("Stream entry without fields.");
                    if (any && id <= previous) throw new RdbFormatException("Stream entries out of order.");
                    previous = id;
                    any = true;
                    seenLive++;
                    env.Entries.Add(new StreamEntry(id, fields));
                }
                if (seenLive != count || seenDeleted != deleted) throw new RdbFormatException("Stream listpack integrity check failed.");
                live += (ulong)count;
            }
            ulong length = r.ReadLength();
            env.LastId = new StreamId(r.ReadLength(), r.ReadLength());
            if (version >= 2)
            {
                meta.FirstId = new StreamId(r.ReadLength(), r.ReadLength());
                env.MaxDeletedId = new StreamId(r.ReadLength(), r.ReadLength());
                ulong added = r.ReadLength();
                if (added > Int64.MaxValue || added < length) throw new RdbFormatException("Stream entries_added inconsistent with length.");
                env.EntriesAdded = (long)added;
            }
            else
            {
                env.MaxDeletedId = StreamId.Min;
                env.EntriesAdded = (long)length;
                meta.FirstId = env.Entries.Count > 0 ? env.Entries[0].Id : StreamId.Min;
            }
            if (length != live) throw new RdbFormatException("Stream length inconsistent with live entries.");

            int groups = r.ReadCount();
            HashSet<string> groupNames = new HashSet<string>(StringComparer.Ordinal);
            for (int g = 0; g < groups; g++)
            {
                StreamGroupSnapshot group = new StreamGroupSnapshot();
                group.Name = r.ReadString();
                if (!groupNames.Add(Convert.ToBase64String(group.Name))) throw new RdbFormatException("Duplicated consumer group name.");
                group.LastDeliveredId = new StreamId(r.ReadLength(), r.ReadLength());
                if (version >= 2)
                {
                    ulong read = r.ReadLength();
                    if (read == UInt64.MaxValue) group.EntriesRead = null;
                    else if (read > Int64.MaxValue || (long)read > env.EntriesAdded) throw new RdbFormatException("Stream cgroup entries_read inconsistent with entries_added.");
                    else group.EntriesRead = (long)read;
                }
                else
                {
                    group.EntriesRead = EstimateEntriesRead(env, meta.FirstId!.Value, group.LastDeliveredId);
                }
                SortedDictionary<StreamId, StreamPendingEntry> pel = new SortedDictionary<StreamId, StreamPendingEntry>();
                int pelSize = r.ReadCount();
                for (int i = 0; i < pelSize; i++)
                {
                    StreamId id = r.ReadRawStreamId();
                    StreamPendingEntry pe = new StreamPendingEntry { Id = id, Consumer = Array.Empty<byte>() };
                    pe.DeliveredUnixMs = r.ReadInt64();
                    pe.DeliveryCount = unchecked((long)r.ReadLength());
                    if (pel.ContainsKey(id)) throw new RdbFormatException("Duplicated global PEL entry.");
                    pel.Add(id, pe);
                }
                HashSet<StreamId> owned = new HashSet<StreamId>();
                int consumers = r.ReadCount();
                HashSet<string> consumerNames = new HashSet<string>(StringComparer.Ordinal);
                for (int c = 0; c < consumers; c++)
                {
                    RdbStreamConsumer consumer = new RdbStreamConsumer { Group = group.Name };
                    consumer.Name = r.ReadString();
                    if (!consumerNames.Add(Convert.ToBase64String(consumer.Name))) throw new RdbFormatException("Duplicate stream consumer detected.");
                    consumer.SeenUnixMs = r.ReadInt64();
                    consumer.ActiveUnixMs = version >= 3 ? r.ReadInt64() : consumer.SeenUnixMs;
                    group.Consumers.Add(consumer.Name);
                    meta.Consumers.Add(consumer);
                    int own = r.ReadCount();
                    for (int i = 0; i < own; i++)
                    {
                        StreamId id = r.ReadRawStreamId();
                        StreamPendingEntry? pe;
                        if (!pel.TryGetValue(id, out pe) || pe == null) throw new RdbFormatException("Consumer entry not found in group global PEL.");
                        if (!owned.Add(id)) throw new RdbFormatException("Stream consumer PEL entry already has a consumer assigned.");
                        pe.Consumer = consumer.Name;
                    }
                }
                if (version >= 5)
                {
                    int nacked = r.ReadCount();
                    for (int i = 0; i < nacked; i++)
                    {
                        StreamId id = r.ReadRawStreamId();
                        if (!pel.ContainsKey(id)) throw new RdbFormatException("Stream NACK zone entry not found in group global PEL.");
                        if (owned.Contains(id)) throw new RdbFormatException("Stream NACK zone entry has a consumer assigned.");
                        meta.NackedEntries.Add(new RdbStreamNackedEntry { Group = group.Name, Id = id });
                    }
                }
                group.PendingEntries.AddRange(pel.Values);
                group.Pending = group.PendingEntries.Count;
                env.Groups.Add(group);
            }
            if (version >= 4)
            {
                ulong duration = r.ReadLength();
                if (duration < 1 || duration > 86400) throw new RdbFormatException("Stream IDMP duration out of range.");
                meta.IdmpDurationSeconds = (long)duration;
                ulong max = r.ReadLength();
                if (max < 1 || max > 10000) throw new RdbFormatException("Stream IDMP max entries out of range.");
                meta.IdmpMaxEntries = (long)max;
                int producers = r.ReadCount();
                for (int i = 0; i < producers; i++)
                {
                    RdbStreamIdmpProducer producer = new RdbStreamIdmpProducer();
                    producer.ProducerId = r.ReadString();
                    int count = r.ReadCount();
                    for (int k = 0; k < count; k++)
                    {
                        RdbStreamIdmpEntry e = new RdbStreamIdmpEntry();
                        e.Iid = r.ReadString();
                        e.Id = new StreamId(r.ReadLength(), r.ReadLength());
                        producer.Entries.Add(e);
                    }
                    if (producer.Entries.Count > 0) meta.IdmpProducers.Add(producer);
                }
                meta.IidsAdded = unchecked((long)r.ReadLength());
                meta.IidsDuplicates = unchecked((long)r.ReadLength());
            }
            env.Count = env.Entries.Count;
            return new RdbValue { ValueType = ValueTypeEnum.Stream, RdbType = t, Envelope = env, Stream = meta };
        }

        private static long? EstimateEntriesRead(StreamEnvelope s, StreamId firstId, StreamId id)
        {
            // streamEstimateDistanceFromFirstEverEntry, used for groups loaded from version 1 streams.
            long length = s.Entries.Count;
            if (s.EntriesAdded == 0) return 0;
            if (length == 0 && id.CompareTo(s.LastId) < 1) return s.EntriesAdded;
            bool idZero = id.Ms == 0 && id.Seq == 0;
            if (!idZero && id.CompareTo(s.MaxDeletedId) < 0) return null;
            int cmpLast = id.CompareTo(s.LastId);
            if (cmpLast == 0) return s.EntriesAdded;
            if (cmpLast > 0) return null;
            int cmpFirst = id.CompareTo(firstId);
            bool noDeletes = (s.MaxDeletedId.Ms == 0 && s.MaxDeletedId.Seq == 0) || s.MaxDeletedId.CompareTo(firstId) < 0;
            if (noDeletes)
            {
                if (cmpFirst < 0) return s.EntriesAdded - length;
                if (cmpFirst == 0) return s.EntriesAdded - length + 1;
            }
            return null;
        }

        private static long StreamInt(List<ListpackEntry> lp, ref int p)
        {
            if (p >= lp.Count) throw new RdbFormatException("Stream listpack integrity check failed.");
            long v;
            if (!lp[p].TryGetInteger(out v)) throw new RdbFormatException("Stream listpack integrity check failed.");
            p++;
            return v;
        }

        private static byte[] StreamBytes(List<ListpackEntry> lp, ref int p)
        {
            if (p >= lp.Count) throw new RdbFormatException("Stream listpack integrity check failed.");
            return lp[p++].ToBytes();
        }

        private static RdbValue DecodeModule(RdbReader r)
        {
            ulong id = r.ReadLength();
            int encver;
            string name = DecodeModuleId(id, out encver);
            ValueTypeEnum type;
            if (!RdbValue.TryGetModuleValueType(name, out type)) throw new RdbFormatException("Unknown module type '" + name + "'.");
            RdbModuleValue module = new RdbModuleValue { TypeName = name, EncodingVersion = encver };
            while (true)
            {
                ulong op = r.ReadLength();
                if (op == (ulong)RdbModuleOpcodeEnum.Eof) break;
                switch ((RdbModuleOpcodeEnum)op)
                {
                    case RdbModuleOpcodeEnum.SignedInteger:
                        module.Items.Add(RdbModuleItem.Signed(unchecked((long)r.ReadLength())));
                        break;
                    case RdbModuleOpcodeEnum.UnsignedInteger:
                        module.Items.Add(RdbModuleItem.Unsigned(r.ReadLength()));
                        break;
                    case RdbModuleOpcodeEnum.Float:
                        module.Items.Add(RdbModuleItem.FromFloat(r.ReadBinaryFloat()));
                        break;
                    case RdbModuleOpcodeEnum.Double:
                        module.Items.Add(RdbModuleItem.FromDouble(r.ReadBinaryDouble()));
                        break;
                    case RdbModuleOpcodeEnum.String:
                        module.Items.Add(RdbModuleItem.FromBytes(r.ReadString()));
                        break;
                    default:
                        throw new RdbFormatException("Unknown module opcode.");
                }
            }
            return new RdbValue { ValueType = type, RdbType = RdbObjectTypeEnum.Module2, Module = module };
        }

        #endregion

        #region Private-Methods-Encode

        private static void EncodeModule(RdbWriter w, RdbModuleValue module)
        {
            w.WriteByte((byte)RdbObjectTypeEnum.Module2);
            w.WriteLength(EncodeModuleId(module.TypeName, module.EncodingVersion));
            foreach (RdbModuleItem item in module.Items)
            {
                w.WriteLength((ulong)item.Kind);
                switch (item.Kind)
                {
                    case RdbModuleOpcodeEnum.SignedInteger:
                    case RdbModuleOpcodeEnum.UnsignedInteger:
                        w.WriteLength(item.Integer);
                        break;
                    case RdbModuleOpcodeEnum.Float:
                        w.WriteBinaryFloat((float)item.Double);
                        break;
                    case RdbModuleOpcodeEnum.Double:
                        w.WriteBinaryDouble(item.Double);
                        break;
                    case RdbModuleOpcodeEnum.String:
                        w.WriteString(item.Bytes);
                        break;
                    default:
                        throw new ArgumentException("Invalid module item.", nameof(module));
                }
            }
            w.WriteLength((ulong)RdbModuleOpcodeEnum.Eof);
        }

        private void EncodeList(RdbWriter w, ListEnvelope l)
        {
            if (l.Elements.Count == 0) throw new ArgumentException("An empty list has no DUMP payload.", nameof(l));
            int fill = _ListMaxListpackSize;
            long sizeLimit = fill < 0 ? _OptimizationLevel[Math.Min(-fill - 1, _OptimizationLevel.Length - 1)] : Int64.MaxValue;
            long countLimit = fill < 0 ? Int64.MaxValue : fill;

            long sum = 7;
            foreach (byte[] e in l.Elements) sum += e.Length;
            w.WriteByte((byte)RdbObjectTypeEnum.ListQuicklist2);
            if (!ExceedsLimit(fill, sizeLimit, countLimit, sum, l.Elements.Count))
            {
                w.WriteLength(1UL);
                w.WriteLength(2UL);
                w.WriteString(ListpackCodec.Encode(l.Elements));
                return;
            }

            List<byte[]> nodeData = new List<byte[]>();
            List<int> nodeContainers = new List<int>();
            ListpackBuilder? tail = null;
            foreach (byte[] e in l.Elements)
            {
                long sz = e.Length;
                bool large = fill >= 0 ? sz > _SizeSafetyLimit : sz > sizeLimit;
                if (large)
                {
                    if (tail != null)
                    {
                        nodeData.Add(tail.ToArray());
                        nodeContainers.Add(2);
                        tail = null;
                    }
                    nodeData.Add(e);
                    nodeContainers.Add(1);
                    continue;
                }
                if (tail != null && !ExceedsLimit(fill, sizeLimit, countLimit, tail.ByteCount + sz + _SizeEstimateOverhead, tail.Count + 1))
                {
                    tail.AppendString(e);
                    continue;
                }
                if (tail != null)
                {
                    nodeData.Add(tail.ToArray());
                    nodeContainers.Add(2);
                }
                tail = new ListpackBuilder();
                tail.AppendString(e);
            }
            if (tail != null)
            {
                nodeData.Add(tail.ToArray());
                nodeContainers.Add(2);
            }
            w.WriteLength((ulong)nodeData.Count);
            for (int i = 0; i < nodeData.Count; i++)
            {
                w.WriteLength((ulong)nodeContainers[i]);
                w.WriteString(nodeData[i]);
            }
        }

        private static bool ExceedsLimit(int fill, long sizeLimit, long countLimit, long newSize, long newCount)
        {
            if (fill < 0) return newSize > sizeLimit;
            if (newSize > _SizeSafetyLimit) return true;
            return newCount > countLimit;
        }

        private static List<RdbSetMemberExpiry> EnvelopeExpiries(SetEnvelope s)
        {
            List<RdbSetMemberExpiry> list = new List<RdbSetMemberExpiry>(s.MemberExpiries.Count);
            foreach (SetMemberExpiry e in s.MemberExpiries) list.Add(new RdbSetMemberExpiry(e.Member, e.ToUnixMs()));
            return list;
        }

        private void EncodeSet(RdbWriter w, SetEnvelope s, List<RdbSetMemberExpiry> expiries)
        {
            if (s.Members.Count == 0) throw new ArgumentException("An empty set has no DUMP payload.", nameof(s));
            Dictionary<string, long> ttl = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (RdbSetMemberExpiry e in expiries) ttl[Convert.ToBase64String(e.Member)] = e.ExpiresUnixMs;

            bool allInts = s.Members.Count <= _SetMaxIntsetEntries;
            bool small = s.Members.Count <= _SetMaxListpackEntries;
            List<long> ints = new List<long>();
            foreach (byte[] m in s.Members)
            {
                long v;
                if (allInts)
                {
                    if (RdbWriter.RedisString2ll(m, out v)) ints.Add(v);
                    else allInts = false;
                }
                if (m.Length > _SetMaxListpackValue) small = false;
            }

            bool hasTtl = false;
            foreach (byte[] m in s.Members)
            {
                if (ttl.ContainsKey(Convert.ToBase64String(m)))
                {
                    hasTtl = true;
                    break;
                }
            }

            if (hasTtl)
            {
                if (small)
                {
                    List<byte[]> withTtl = new List<byte[]>();
                    List<byte[]> without = new List<byte[]>();
                    foreach (byte[] m in s.Members)
                    {
                        if (ttl.ContainsKey(Convert.ToBase64String(m))) withTtl.Add(m);
                        else without.Add(m);
                    }
                    List<byte[]> ordered = StableSortByTtl(withTtl, ttl);
                    w.WriteByte((byte)RdbObjectTypeEnum.SetListpackEx);
                    w.WriteInt64(ttl[Convert.ToBase64String(ordered[0])]);
                    ListpackBuilder b = new ListpackBuilder();
                    foreach (byte[] m in ordered)
                    {
                        b.AppendString(m);
                        b.AppendInteger(ttl[Convert.ToBase64String(m)]);
                    }
                    foreach (byte[] m in without)
                    {
                        b.AppendString(m);
                        b.AppendInteger(0);
                    }
                    w.WriteString(b.ToArray());
                    return;
                }
                long min = Int64.MaxValue;
                foreach (byte[] m in s.Members)
                {
                    long t;
                    if (ttl.TryGetValue(Convert.ToBase64String(m), out t) && t < min) min = t;
                }
                w.WriteByte((byte)RdbObjectTypeEnum.SetMetadata);
                w.WriteInt64(min);
                w.WriteLength((ulong)s.Members.Count);
                foreach (byte[] m in s.Members)
                {
                    long t;
                    w.WriteLength(ttl.TryGetValue(Convert.ToBase64String(m), out t) ? (ulong)(t - min + 1) : 0UL);
                    w.WriteString(m);
                }
                return;
            }

            if (allInts)
            {
                w.WriteByte((byte)RdbObjectTypeEnum.SetIntset);
                w.WriteString(IntsetCodec.Encode(ints));
                return;
            }
            if (small)
            {
                w.WriteByte((byte)RdbObjectTypeEnum.SetListpack);
                w.WriteString(ListpackCodec.Encode(s.Members));
                return;
            }
            w.WriteByte((byte)RdbObjectTypeEnum.Set);
            w.WriteLength((ulong)s.Members.Count);
            foreach (byte[] m in s.Members) w.WriteString(m);
        }

        private static List<byte[]> StableSortByTtl(List<byte[]> members, Dictionary<string, long> ttl)
        {
            List<KeyValuePair<int, byte[]>> indexed = new List<KeyValuePair<int, byte[]>>();
            for (int i = 0; i < members.Count; i++) indexed.Add(new KeyValuePair<int, byte[]>(i, members[i]));
            indexed.Sort((a, b) =>
            {
                int c = ttl[Convert.ToBase64String(a.Value)].CompareTo(ttl[Convert.ToBase64String(b.Value)]);
                return c != 0 ? c : a.Key.CompareTo(b.Key);
            });
            List<byte[]> result = new List<byte[]>();
            foreach (KeyValuePair<int, byte[]> kv in indexed) result.Add(kv.Value);
            return result;
        }

        private void EncodeSortedSet(RdbWriter w, SortedSetEnvelope z)
        {
            if (z.Entries.Count == 0) throw new ArgumentException("An empty sorted set has no DUMP payload.", nameof(z));
            List<SortedSetEntry> sorted = new List<SortedSetEntry>(z.Entries);
            sorted.Sort(SortedSetEntry.Compare);
            bool small = sorted.Count <= _ZsetMaxListpackEntries;
            foreach (SortedSetEntry e in sorted)
            {
                if (e.Member.Length > _ZsetMaxListpackValue)
                {
                    small = false;
                    break;
                }
            }
            if (small)
            {
                ListpackBuilder b = new ListpackBuilder();
                foreach (SortedSetEntry e in sorted)
                {
                    b.AppendString(e.Member);
                    long lv;
                    if (RedisDouble.TryDoubleToLong(e.Score, out lv)) b.AppendInteger(lv);
                    else b.AppendString(Encoding.ASCII.GetBytes(RedisDouble.Format(e.Score)));
                }
                w.WriteByte((byte)RdbObjectTypeEnum.SortedSetListpack);
                w.WriteString(b.ToArray());
                return;
            }
            w.WriteByte((byte)RdbObjectTypeEnum.SortedSet2);
            w.WriteLength((ulong)sorted.Count);
            for (int i = sorted.Count - 1; i >= 0; i--)
            {
                w.WriteString(sorted[i].Member);
                w.WriteBinaryDouble(sorted[i].Score);
            }
        }

        private void EncodeHash(RdbWriter w, HashEnvelope h)
        {
            if (h.Fields.Count == 0) throw new ArgumentException("An empty hash has no DUMP payload.", nameof(h));
            bool small = h.Fields.Count <= _HashMaxListpackEntries;
            bool hasTtl = false;
            foreach (HashFieldEntry f in h.Fields)
            {
                if (f.Field.Length > _HashMaxListpackValue || f.Value.Length > _HashMaxListpackValue) small = false;
                if (f.ExpiresUtc.HasValue) hasTtl = true;
            }
            if (!hasTtl)
            {
                if (small)
                {
                    ListpackBuilder b = new ListpackBuilder();
                    foreach (HashFieldEntry f in h.Fields)
                    {
                        b.AppendString(f.Field);
                        b.AppendString(f.Value);
                    }
                    w.WriteByte((byte)RdbObjectTypeEnum.HashListpack);
                    w.WriteString(b.ToArray());
                    return;
                }
                w.WriteByte((byte)RdbObjectTypeEnum.Hash);
                w.WriteLength((ulong)h.Fields.Count);
                foreach (HashFieldEntry f in h.Fields)
                {
                    w.WriteString(f.Field);
                    w.WriteString(f.Value);
                }
                return;
            }

            if (small)
            {
                List<KeyValuePair<int, HashFieldEntry>> withTtl = new List<KeyValuePair<int, HashFieldEntry>>();
                List<HashFieldEntry> without = new List<HashFieldEntry>();
                for (int i = 0; i < h.Fields.Count; i++)
                {
                    if (h.Fields[i].ExpiresUtc.HasValue) withTtl.Add(new KeyValuePair<int, HashFieldEntry>(i, h.Fields[i]));
                    else without.Add(h.Fields[i]);
                }
                withTtl.Sort((a, b) =>
                {
                    int c = ToUnixMs(a.Value.ExpiresUtc!.Value).CompareTo(ToUnixMs(b.Value.ExpiresUtc!.Value));
                    return c != 0 ? c : a.Key.CompareTo(b.Key);
                });
                ListpackBuilder b = new ListpackBuilder();
                foreach (KeyValuePair<int, HashFieldEntry> kv in withTtl)
                {
                    b.AppendString(kv.Value.Field);
                    b.AppendString(kv.Value.Value);
                    b.AppendInteger(ToUnixMs(kv.Value.ExpiresUtc!.Value));
                }
                foreach (HashFieldEntry f in without)
                {
                    b.AppendString(f.Field);
                    b.AppendString(f.Value);
                    b.AppendInteger(0);
                }
                w.WriteByte((byte)RdbObjectTypeEnum.HashListpackEx);
                w.WriteInt64(ToUnixMs(withTtl[0].Value.ExpiresUtc!.Value));
                w.WriteString(b.ToArray());
                return;
            }

            long min = Int64.MaxValue;
            foreach (HashFieldEntry f in h.Fields)
            {
                if (f.ExpiresUtc.HasValue)
                {
                    long t = ToUnixMs(f.ExpiresUtc.Value);
                    if (t < min) min = t;
                }
            }
            w.WriteByte((byte)RdbObjectTypeEnum.HashMetadata);
            w.WriteInt64(min);
            w.WriteLength((ulong)h.Fields.Count);
            foreach (HashFieldEntry f in h.Fields)
            {
                w.WriteLength(f.ExpiresUtc.HasValue ? (ulong)(ToUnixMs(f.ExpiresUtc.Value) - min + 1) : 0UL);
                w.WriteString(f.Field);
                w.WriteString(f.Value);
            }
        }

        private void EncodeStream(RdbWriter w, StreamEnvelope x, RdbStreamMetadata? meta)
        {
            List<StreamEntry> entries = new List<StreamEntry>(x.Entries);
            entries.Sort((a, b) => a.Id.CompareTo(b.Id));
            List<StreamNode> nodes = BuildStreamNodes(entries);

            w.WriteByte((byte)RdbObjectTypeEnum.StreamListpacks5);
            w.WriteLength((ulong)nodes.Count);
            foreach (StreamNode n in nodes)
            {
                w.WriteString(RdbWriter.EncodeStreamId(n.Master));
                w.WriteString(n.Build());
            }

            StreamId last = x.LastId;
            if (entries.Count > 0 && entries[entries.Count - 1].Id > last) last = entries[entries.Count - 1].Id;
            StreamId first = entries.Count > 0 ? entries[0].Id : (meta != null && meta.FirstId.HasValue ? meta.FirstId.Value : StreamId.Min);
            long added = Math.Max(x.EntriesAdded, entries.Count);

            w.WriteLength((ulong)entries.Count);
            w.WriteLength(last.Ms);
            w.WriteLength(last.Seq);
            w.WriteLength(first.Ms);
            w.WriteLength(first.Seq);
            w.WriteLength(x.MaxDeletedId.Ms);
            w.WriteLength(x.MaxDeletedId.Seq);
            w.WriteLength((ulong)added);

            List<StreamGroupSnapshot> groups = new List<StreamGroupSnapshot>(x.Groups);
            groups.Sort((a, b) => ByteOrder.CompareBytes(a.Name, b.Name));
            w.WriteLength((ulong)groups.Count);
            foreach (StreamGroupSnapshot g in groups) EncodeStreamGroup(w, g, meta);

            long duration = meta != null ? meta.IdmpDurationSeconds : 100;
            long maxEntries = meta != null ? meta.IdmpMaxEntries : 100;
            w.WriteLength((ulong)duration);
            w.WriteLength((ulong)maxEntries);
            List<RdbStreamIdmpProducer> producers = meta != null ? new List<RdbStreamIdmpProducer>(meta.IdmpProducers) : new List<RdbStreamIdmpProducer>();
            producers.Sort((a, b) => ByteOrder.CompareBytes(a.ProducerId, b.ProducerId));
            w.WriteLength((ulong)producers.Count);
            foreach (RdbStreamIdmpProducer p in producers)
            {
                w.WriteString(p.ProducerId);
                w.WriteLength((ulong)p.Entries.Count);
                foreach (RdbStreamIdmpEntry e in p.Entries)
                {
                    w.WriteString(e.Iid);
                    w.WriteLength(e.Id.Ms);
                    w.WriteLength(e.Id.Seq);
                }
            }
            w.WriteLength(meta != null ? meta.IidsAdded : 0L);
            w.WriteLength(meta != null ? meta.IidsDuplicates : 0L);
        }

        private static void EncodeStreamGroup(RdbWriter w, StreamGroupSnapshot g, RdbStreamMetadata? meta)
        {
            w.WriteString(g.Name);
            w.WriteLength(g.LastDeliveredId.Ms);
            w.WriteLength(g.LastDeliveredId.Seq);
            w.WriteLength(g.EntriesRead.HasValue ? g.EntriesRead.Value : -1L);

            List<StreamPendingEntry> pel = new List<StreamPendingEntry>(g.PendingEntries);
            pel.Sort((a, b) => a.Id.CompareTo(b.Id));
            w.WriteLength((ulong)pel.Count);
            foreach (StreamPendingEntry pe in pel)
            {
                w.WriteRawStreamId(pe.Id);
                w.WriteInt64(pe.DeliveredUnixMs);
                w.WriteLength(pe.DeliveryCount);
            }

            List<byte[]> names = new List<byte[]>();
            HashSet<string> known = new HashSet<string>(StringComparer.Ordinal);
            foreach (byte[] c in g.Consumers)
            {
                if (known.Add(Convert.ToBase64String(c))) names.Add(c);
            }
            HashSet<StreamId> nacked = new HashSet<StreamId>();
            List<StreamId> nackOrder = new List<StreamId>();
            if (meta != null)
            {
                foreach (RdbStreamNackedEntry n in meta.NackedEntries)
                {
                    if (n.Group.AsSpan().SequenceEqual(g.Name) && nacked.Add(n.Id)) nackOrder.Add(n.Id);
                }
            }
            foreach (StreamPendingEntry pe in pel)
            {
                if (nacked.Contains(pe.Id)) continue;
                if (pe.Consumer.Length == 0 && !known.Contains(Convert.ToBase64String(pe.Consumer)))
                {
                    nacked.Add(pe.Id);
                    nackOrder.Add(pe.Id);
                    continue;
                }
                if (known.Add(Convert.ToBase64String(pe.Consumer))) names.Add(pe.Consumer);
            }
            names.Sort((a, b) => ByteOrder.CompareBytes(a, b));
            w.WriteLength((ulong)names.Count);
            foreach (byte[] name in names)
            {
                RdbStreamConsumer? times = null;
                if (meta != null)
                {
                    foreach (RdbStreamConsumer c in meta.Consumers)
                    {
                        if (c.Group.AsSpan().SequenceEqual(g.Name) && c.Name.AsSpan().SequenceEqual(name))
                        {
                            times = c;
                            break;
                        }
                    }
                }
                List<StreamId> own = new List<StreamId>();
                long latest = -1;
                foreach (StreamPendingEntry pe in pel)
                {
                    if (nacked.Contains(pe.Id)) continue;
                    if (!pe.Consumer.AsSpan().SequenceEqual(name)) continue;
                    own.Add(pe.Id);
                    if (pe.DeliveredUnixMs > latest) latest = pe.DeliveredUnixMs;
                }
                w.WriteString(name);
                w.WriteInt64(times != null ? times.SeenUnixMs : Math.Max(latest, 0));
                w.WriteInt64(times != null ? times.ActiveUnixMs : latest);
                w.WriteLength((ulong)own.Count);
                foreach (StreamId id in own) w.WriteRawStreamId(id);
            }

            w.WriteLength((ulong)nackOrder.Count);
            foreach (StreamId id in nackOrder) w.WriteRawStreamId(id);
        }

        private List<StreamNode> BuildStreamNodes(List<StreamEntry> entries)
        {
            List<StreamNode> nodes = new List<StreamNode>();
            long maxBytes = _StreamNodeMaxBytes;
            if (maxBytes == 0 || maxBytes > _StreamListpackMaxSize) maxBytes = _StreamListpackMaxSize;
            StreamNode? node = null;
            foreach (StreamEntry e in entries)
            {
                long total = 0;
                for (int i = 0; i < e.Fields.Count; i++) total += e.Fields[i].Length;
                if (node != null)
                {
                    if (node.ByteCount() + total >= maxBytes) node = null;
                    else if (_StreamNodeMaxEntries > 0 && node.Entries.Count >= _StreamNodeMaxEntries) node = null;
                }
                if (node == null)
                {
                    node = new StreamNode(e);
                    nodes.Add(node);
                }
                node.Add(e);
            }
            return nodes;
        }

        #endregion

        #region Private-Classes

        private sealed class StreamNode
        {
            public StreamId Master { get; }

            public List<byte[]> MasterFields { get; } = new List<byte[]>();

            public List<StreamEntry> Entries { get; } = new List<StreamEntry>();

            public List<bool> SameFields { get; } = new List<bool>();

            private long _EntryBytes = 0;

            private readonly long _MasterBytes = 0;

            public StreamNode(StreamEntry first)
            {
                Master = first.Id;
                for (int i = 0; i < first.Fields.Count; i += 2) MasterFields.Add(first.Fields[i]);
                _MasterBytes = ListpackCodec.IntegerEntrySize(0) + ListpackCodec.IntegerEntrySize(MasterFields.Count);
                foreach (byte[] f in MasterFields) _MasterBytes += ListpackCodec.EntrySize(f);
                _MasterBytes += ListpackCodec.IntegerEntrySize(0);
            }

            public long ByteCount()
            {
                return 6 + 1 + ListpackCodec.IntegerEntrySize(Entries.Count) + _MasterBytes + _EntryBytes;
            }

            public void Add(StreamEntry e)
            {
                int numFields = e.Fields.Count / 2;
                bool same = numFields == MasterFields.Count;
                for (int i = 0; same && i < numFields; i++) same = e.Fields[i * 2].AsSpan().SequenceEqual(MasterFields[i]);
                long size = ListpackCodec.IntegerEntrySize(same ? 2 : 0);
                size += ListpackCodec.IntegerEntrySize(unchecked((long)(e.Id.Ms - Master.Ms)));
                size += ListpackCodec.IntegerEntrySize(unchecked((long)(e.Id.Seq - Master.Seq)));
                if (!same) size += ListpackCodec.IntegerEntrySize(numFields);
                for (int i = 0; i < numFields; i++)
                {
                    if (!same) size += ListpackCodec.EntrySize(e.Fields[i * 2]);
                    size += ListpackCodec.EntrySize(e.Fields[i * 2 + 1]);
                }
                long lpCount = same ? numFields + 3 : numFields * 2 + 4;
                size += ListpackCodec.IntegerEntrySize(lpCount);
                _EntryBytes += size;
                Entries.Add(e);
                SameFields.Add(same);
            }

            public byte[] Build()
            {
                ListpackBuilder b = new ListpackBuilder();
                b.AppendInteger(Entries.Count);
                b.AppendInteger(0);
                b.AppendInteger(MasterFields.Count);
                foreach (byte[] f in MasterFields) b.AppendString(f);
                b.AppendInteger(0);
                for (int k = 0; k < Entries.Count; k++)
                {
                    StreamEntry e = Entries[k];
                    bool same = SameFields[k];
                    int numFields = e.Fields.Count / 2;
                    b.AppendInteger(same ? 2 : 0);
                    b.AppendInteger(unchecked((long)(e.Id.Ms - Master.Ms)));
                    b.AppendInteger(unchecked((long)(e.Id.Seq - Master.Seq)));
                    if (!same) b.AppendInteger(numFields);
                    for (int i = 0; i < numFields; i++)
                    {
                        if (!same) b.AppendString(e.Fields[i * 2]);
                        b.AppendString(e.Fields[i * 2 + 1]);
                    }
                    b.AppendInteger(same ? numFields + 3 : numFields * 2 + 4);
                }
                return b.ToArray();
            }
        }

        #endregion
    }
}
