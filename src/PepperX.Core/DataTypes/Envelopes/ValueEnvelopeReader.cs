namespace PepperX.Core.DataTypes.Envelopes
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Text.Json;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Reads and validates a structured-value JSON envelope sent on a write. Every problem is reported as an
    /// <see cref="InvalidValueEnvelopeException"/> naming the JSON path, and an envelope larger than the cap as
    /// an <see cref="ObjectTooLargeException"/>. <c>Count</c>, <c>Truncated</c>, <c>LastId</c>, and a group's
    /// <c>Pending</c> are ignored.
    /// <para>
    /// The reader walks the UTF-8 bytes with <see cref="Utf8JsonReader"/> (two passes: the first finds
    /// <c>Type</c> and <c>Encoding</c> wherever they are, the second reads the members), decodes strings
    /// straight into member byte arrays, and builds JSON paths only when reporting a problem, so reading an
    /// envelope allocates little beyond the members themselves.
    /// </para>
    /// </summary>
    public static class ValueEnvelopeReader
    {
        #region Private-Members

        private static readonly JsonReaderOptions _Options = new JsonReaderOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 512
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read an envelope.
        /// </summary>
        /// <param name="json">UTF-8 JSON.</param>
        /// <param name="maxBytes">Size cap (<c>Storage.MaxStructuredWriteBytes</c>).</param>
        /// <returns>Envelope, with members in the order given.</returns>
        public static ValueEnvelope Read(ReadOnlyMemory<byte> json, long maxBytes)
        {
            if (json.Length > maxBytes)
            {
                throw new ObjectTooLargeException("The envelope is " + json.Length + " bytes, larger than Storage.MaxStructuredWriteBytes (" + maxBytes + ").");
            }

            try
            {
                ValueTypeEnum type;
                bool base64;
                ReadHeader(json.Span, out type, out base64);
                if (PepperX.Core.DataTypes.Probabilistic.SketchStorage.IsSketchType(type))
                {
                    return PepperX.Core.DataTypes.Probabilistic.SketchEnvelopeCodec.Read(json.Span, type, null);
                }
                if (type == ValueTypeEnum.TimeSeries) return TimeSeriesEnvelopeCodec.ReadJson(json.Span);
                return ReadBody(json.Span, type, base64);
            }
            catch (JsonException e)
            {
                throw new InvalidValueEnvelopeException("$", "The envelope is not valid JSON: " + e.Message);
            }
        }

        #endregion

        #region Private-Methods

        private static void ReadHeader(ReadOnlySpan<byte> json, out ValueTypeEnum type, out bool base64)
        {
            Utf8JsonReader r = new Utf8JsonReader(json, _Options);
            if (!r.Read() || r.TokenType != JsonTokenType.StartObject) throw Bad("$", "The envelope must be a JSON object.");

            string? typeName = null;
            bool sawType = false;
            bool sawValue = false;
            base64 = false;
            while (Next(ref r) == JsonTokenType.PropertyName)
            {
                if (r.ValueTextEquals("Type"))
                {
                    Next(ref r);
                    if (r.TokenType != JsonTokenType.String) throw Bad("$.Type", "Type must be a string.");
                    typeName = r.GetString();
                    sawType = true;
                }
                else if (r.ValueTextEquals("Encoding"))
                {
                    Next(ref r);
                    if (r.TokenType == JsonTokenType.Null) continue;
                    if (r.TokenType == JsonTokenType.String && r.ValueTextEquals(nameof(ValueEnvelopeEncodingEnum.Utf8))) base64 = false;
                    else if (r.TokenType == JsonTokenType.String && r.ValueTextEquals(nameof(ValueEnvelopeEncodingEnum.Base64))) base64 = true;
                    else throw Bad("$.Encoding", "Encoding must be \"Utf8\" or \"Base64\".");
                }
                else
                {
                    if (r.ValueTextEquals("Value")) sawValue = true;
                    Next(ref r);
                    r.Skip();
                }
            }
            if (r.Read()) throw Bad("$", "Unexpected content after the envelope.");

            if (!sawType) throw Bad("$.Type", "Type is required.");
            typeName ??= String.Empty;
            if (typeName.Length == 0 || !Char.IsLetter(typeName[0]) || !Enum.TryParse(typeName, false, out type) || !Enum.IsDefined(typeof(ValueTypeEnum), type))
            {
                throw Bad("$.Type", "Unknown type '" + typeName + "'.");
            }
            if (type == ValueTypeEnum.String)
            {
                throw Bad("$.Type", "A String is written as its bytes with any content type other than " + ValueEnvelope.ContentType + ", not as an envelope.");
            }
            if (type != ValueTypeEnum.Hash && type != ValueTypeEnum.List && type != ValueTypeEnum.Set && type != ValueTypeEnum.SortedSet
                && type != ValueTypeEnum.Stream && type != ValueTypeEnum.Json && !PepperX.Core.DataTypes.Probabilistic.SketchStorage.IsSketchType(type)
                && type != ValueTypeEnum.VectorSet && type != ValueTypeEnum.TimeSeries)
            {
                throw Bad("$.Type", "Envelopes of type " + type + " are not supported yet.");
            }
            if (!sawValue) throw Bad("$.Value", "Value is required.");
        }

        private static ValueEnvelope ReadBody(ReadOnlySpan<byte> json, ValueTypeEnum type, bool base64)
        {
            Utf8JsonReader r = new Utf8JsonReader(json, _Options);
            r.Read();

            HashEnvelope? hash = null;
            List<PendingExpiry>? expiries = null;
            ValueEnvelope? result = null;
            StreamEnvelope? stream = type == ValueTypeEnum.Stream ? new StreamEnvelope() : null;
            List<StreamGroupSnapshot>? groups = null;
            PepperX.Core.DataTypes.Vectors.VectorSetEnvelope? vectors = type == ValueTypeEnum.VectorSet ? new PepperX.Core.DataTypes.Vectors.VectorSetEnvelope() : null;

            while (Next(ref r) == JsonTokenType.PropertyName)
            {
                if (r.ValueTextEquals("Value"))
                {
                    Next(ref r);
                    switch (type)
                    {
                        case ValueTypeEnum.Json:
                            int start = (int)r.TokenStartIndex;
                            r.Skip();
                            int end = (int)r.BytesConsumed;
                            result = new JsonEnvelope { Document = CanonicalJson(json.Slice(start, end - start)) };
                            break;
                        case ValueTypeEnum.Hash:
                            hash = ReadHashValue(ref r, base64);
                            result = hash;
                            break;
                        case ValueTypeEnum.List:
                            result = ReadList(ref r, base64);
                            break;
                        case ValueTypeEnum.Set:
                            result = ReadSet(ref r, base64);
                            break;
                        case ValueTypeEnum.SortedSet:
                            result = ReadSortedSet(ref r, base64);
                            break;
                        case ValueTypeEnum.Stream:
                            ReadStreamEntries(ref r, base64, stream!);
                            result = stream;
                            break;
                        case ValueTypeEnum.VectorSet:
                            PepperX.Core.DataTypes.Vectors.VectorSetEnvelopeCodec.ReadValue(ref r, json, base64, vectors!);
                            result = vectors;
                            break;
                    }
                }
                else if (type == ValueTypeEnum.Hash && r.ValueTextEquals("FieldExpiresUtc"))
                {
                    Next(ref r);
                    expiries = ReadExpiries(ref r, base64);
                }
                else if (type == ValueTypeEnum.Set && r.ValueTextEquals("MemberExpiresUtc"))
                {
                    Next(ref r);
                    expiries = ReadExpiries(ref r, base64, "$.MemberExpiresUtc", "MemberExpiresUtc must be an object of members to UTC times.", "A member expiry");
                }
                else if (type == ValueTypeEnum.Stream && r.ValueTextEquals("Groups"))
                {
                    Next(ref r);
                    groups = ReadGroups(ref r, base64);
                }
                else if (type == ValueTypeEnum.VectorSet && PepperX.Core.DataTypes.Vectors.VectorSetEnvelopeCodec.IsHeaderProperty(ref r))
                {
                    PepperX.Core.DataTypes.Vectors.VectorSetEnvelopeCodec.ReadHeaderProperty(ref r, vectors!);
                }
                else
                {
                    Next(ref r);
                    r.Skip();
                }
            }

            if (hash != null && expiries != null) ApplyExpiries(hash, expiries);
            SetEnvelope? set = result as SetEnvelope;
            if (set != null && expiries != null) ApplyMemberExpiries(set, expiries);
            if (stream != null && groups != null) stream.Groups = groups;
            if (vectors != null) PepperX.Core.DataTypes.Vectors.VectorSetEnvelopeCodec.Validate(vectors);
            result!.Count = result.PresentCount();
            return result;
        }

        private static HashEnvelope ReadHashValue(ref Utf8JsonReader r, bool base64)
        {
            if (r.TokenType != JsonTokenType.StartObject) throw Bad("$.Value", "A Hash value must be an object of field names to values.");
            HashEnvelope h = new HashEnvelope();
            HashSet<byte[]> seen = new HashSet<byte[]>(ByteOrder.Instance);
            while (Next(ref r) == JsonTokenType.PropertyName)
            {
                byte[] field = Decode(ref r, base64, "$.Value", -1);
                if (!seen.Add(field)) throw Bad(PropertyPath("$.Value", field, base64), "Duplicate hash field.");
                Next(ref r);
                byte[] value = StringBytes(ref r, base64, PropertyPathLazy("$.Value", field, base64));
                h.Fields.Add(new HashFieldEntry(field, value));
            }
            return h;
        }

        private static List<PendingExpiry> ReadExpiries(ref Utf8JsonReader r, bool base64)
        {
            return ReadExpiries(ref r, base64, "$.FieldExpiresUtc", "FieldExpiresUtc must be an object of field names to UTC times.", "A field expiry");
        }

        private static List<PendingExpiry> ReadExpiries(ref Utf8JsonReader r, bool base64, string property, string shapeError, string what)
        {
            List<PendingExpiry> list = new List<PendingExpiry>();
            if (r.TokenType == JsonTokenType.Null) return list;
            if (r.TokenType != JsonTokenType.StartObject) throw Bad(property, shapeError);
            while (Next(ref r) == JsonTokenType.PropertyName)
            {
                byte[] field = Decode(ref r, base64, property, -1);
                string path = PropertyPath(property, field, base64);
                Next(ref r);
                DateTime t;
                if (r.TokenType != JsonTokenType.String
                    || !DateTime.TryParse(r.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t))
                {
                    throw Bad(path, what + " must be an ISO 8601 UTC time such as \"2026-12-06T00:00:00.000Z\".");
                }
                list.Add(new PendingExpiry(field, DateTime.SpecifyKind(t, DateTimeKind.Utc), path));
            }
            return list;
        }

        private static void ApplyExpiries(HashEnvelope h, List<PendingExpiry> expiries)
        {
            Dictionary<byte[], int> index = new Dictionary<byte[], int>(h.Fields.Count, ByteOrder.Instance);
            for (int i = 0; i < h.Fields.Count; i++) index[h.Fields[i].Field] = i;
            HashSet<byte[]> done = new HashSet<byte[]>(ByteOrder.Instance);
            foreach (PendingExpiry e in expiries)
            {
                int i;
                if (!index.TryGetValue(e.Field, out i)) throw Bad(e.Path, "Expiry for a field that is not in Value.");
                if (!done.Add(e.Field)) throw Bad(e.Path, "Duplicate field expiry.");
                HashFieldEntry f = h.Fields[i];
                h.Fields[i] = new HashFieldEntry(f.Field, f.Value, e.ExpiresUtc);
            }
        }

        private static void ApplyMemberExpiries(SetEnvelope s, List<PendingExpiry> expiries)
        {
            HashSet<byte[]> members = new HashSet<byte[]>(s.Members, ByteOrder.Instance);
            HashSet<byte[]> done = new HashSet<byte[]>(ByteOrder.Instance);
            foreach (PendingExpiry e in expiries)
            {
                if (!members.Contains(e.Field)) throw Bad(e.Path, "Expiry for a member that is not in Value.");
                if (!done.Add(e.Field)) throw Bad(e.Path, "Duplicate member expiry.");
                s.MemberExpiries.Add(new SetMemberExpiry(e.Field, e.ExpiresUtc));
            }
        }

        private static ListEnvelope ReadList(ref Utf8JsonReader r, bool base64)
        {
            if (r.TokenType != JsonTokenType.StartArray) throw Bad("$.Value", "A List value must be an array of strings.");
            ListEnvelope l = new ListEnvelope();
            int i = 0;
            while (Next(ref r) != JsonTokenType.EndArray)
            {
                l.Elements.Add(StringBytes(ref r, base64, new LazyPath("$.Value", i)));
                i++;
            }
            return l;
        }

        private static SetEnvelope ReadSet(ref Utf8JsonReader r, bool base64)
        {
            if (r.TokenType != JsonTokenType.StartArray) throw Bad("$.Value", "A Set value must be an array of strings.");
            SetEnvelope s = new SetEnvelope();
            HashSet<byte[]> seen = new HashSet<byte[]>(ByteOrder.Instance);
            int i = 0;
            while (Next(ref r) != JsonTokenType.EndArray)
            {
                byte[] m = StringBytes(ref r, base64, new LazyPath("$.Value", i));
                if (!seen.Add(m)) throw Bad(new LazyPath("$.Value", i).ToString(), "Duplicate set member.");
                s.Members.Add(m);
                i++;
            }
            return s;
        }

        private static SortedSetEnvelope ReadSortedSet(ref Utf8JsonReader r, bool base64)
        {
            if (r.TokenType != JsonTokenType.StartArray) throw Bad("$.Value", "A SortedSet value must be an array of { \"Member\", \"Score\" } objects.");
            SortedSetEnvelope z = new SortedSetEnvelope();
            HashSet<byte[]> seen = new HashSet<byte[]>(ByteOrder.Instance);
            int i = 0;
            while (Next(ref r) != JsonTokenType.EndArray)
            {
                LazyPath path = new LazyPath("$.Value", i);
                if (r.TokenType != JsonTokenType.StartObject) throw Bad(path.ToString(), "A sorted set entry must be an object with Member and Score.");
                byte[]? member = null;
                double? score = null;
                while (Next(ref r) == JsonTokenType.PropertyName)
                {
                    if (r.ValueTextEquals("Member"))
                    {
                        Next(ref r);
                        member = StringBytes(ref r, base64, path.With(".Member"));
                    }
                    else if (r.ValueTextEquals("Score"))
                    {
                        Next(ref r);
                        score = Score(ref r, path.With(".Score"));
                    }
                    else
                    {
                        Next(ref r);
                        r.Skip();
                    }
                }
                if (member == null) throw Bad(path + ".Member", "Member is required.");
                if (!score.HasValue) throw Bad(path + ".Score", "Score is required.");
                if (!seen.Add(member)) throw Bad(path + ".Member", "Duplicate sorted set member.");
                z.Entries.Add(new SortedSetEntry(member, score.Value));
                i++;
            }
            return z;
        }

        private static void ReadStreamEntries(ref Utf8JsonReader r, bool base64, StreamEnvelope x)
        {
            if (r.TokenType != JsonTokenType.StartArray) throw Bad("$.Value", "A Stream value must be an array of { \"Id\", \"Fields\" } objects.");
            StreamId previous = StreamId.Min;
            int i = 0;
            while (Next(ref r) != JsonTokenType.EndArray)
            {
                LazyPath path = new LazyPath("$.Value", i);
                if (r.TokenType != JsonTokenType.StartObject) throw Bad(path.ToString(), "A stream entry must be an object with Id and Fields.");
                StreamId? id = null;
                List<byte[]>? fields = null;
                while (Next(ref r) == JsonTokenType.PropertyName)
                {
                    if (r.ValueTextEquals("Id"))
                    {
                        Next(ref r);
                        id = Id(ref r, path.With(".Id"), false);
                    }
                    else if (r.ValueTextEquals("Fields"))
                    {
                        Next(ref r);
                        if (r.TokenType != JsonTokenType.StartArray) throw Bad(path + ".Fields", "Fields must be an array of field, value strings.");
                        fields = new List<byte[]>();
                        int k = 0;
                        while (Next(ref r) != JsonTokenType.EndArray)
                        {
                            fields.Add(StringBytes(ref r, base64, new LazyPath(path + ".Fields", k)));
                            k++;
                        }
                    }
                    else
                    {
                        Next(ref r);
                        r.Skip();
                    }
                }
                if (!id.HasValue) throw Bad(path + ".Id", "Id is required.");
                if (fields == null) throw Bad(path + ".Fields", "Fields is required.");
                if (fields.Count == 0 || fields.Count % 2 != 0) throw Bad(path + ".Fields", "Fields must hold one or more field, value pairs.");
                if (id.Value <= previous) throw Bad(path + ".Id", "Stream ids must increase.");
                previous = id.Value;
                x.Entries.Add(new StreamEntry(id.Value, fields));
                i++;
            }
            x.LastId = previous;
            x.EntriesAdded = x.Entries.Count;
        }

        private static List<StreamGroupSnapshot> ReadGroups(ref Utf8JsonReader r, bool base64)
        {
            List<StreamGroupSnapshot> groups = new List<StreamGroupSnapshot>();
            if (r.TokenType == JsonTokenType.Null) return groups;
            if (r.TokenType != JsonTokenType.StartArray) throw Bad("$.Groups", "Groups must be an array.");
            HashSet<byte[]> names = new HashSet<byte[]>(ByteOrder.Instance);
            int g = 0;
            while (Next(ref r) != JsonTokenType.EndArray)
            {
                LazyPath path = new LazyPath("$.Groups", g);
                if (r.TokenType != JsonTokenType.StartObject) throw Bad(path.ToString(), "A group must be an object.");
                StreamGroupSnapshot snap = new StreamGroupSnapshot();
                bool named = false;
                while (Next(ref r) == JsonTokenType.PropertyName)
                {
                    if (r.ValueTextEquals("Name"))
                    {
                        Next(ref r);
                        snap.Name = StringBytes(ref r, base64, path.With(".Name"));
                        named = true;
                    }
                    else if (r.ValueTextEquals("LastDeliveredId"))
                    {
                        Next(ref r);
                        snap.LastDeliveredId = Id(ref r, path.With(".LastDeliveredId"), true);
                    }
                    else if (r.ValueTextEquals("EntriesRead"))
                    {
                        Next(ref r);
                        if (r.TokenType == JsonTokenType.Null) continue;
                        long read;
                        if (r.TokenType != JsonTokenType.Number || !r.TryGetInt64(out read) || read < 0)
                        {
                            throw Bad(path + ".EntriesRead", "EntriesRead must be a non-negative integer or null.");
                        }
                        snap.EntriesRead = read;
                    }
                    else if (r.ValueTextEquals("Consumers"))
                    {
                        Next(ref r);
                        if (r.TokenType == JsonTokenType.Null) continue;
                        if (r.TokenType != JsonTokenType.StartArray) throw Bad(path + ".Consumers", "Consumers must be an array of names.");
                        HashSet<byte[]> consumers = new HashSet<byte[]>(ByteOrder.Instance);
                        int c = 0;
                        while (Next(ref r) != JsonTokenType.EndArray)
                        {
                            byte[] consumer = StringBytes(ref r, base64, new LazyPath(path + ".Consumers", c));
                            if (!consumers.Add(consumer)) throw Bad(new LazyPath(path + ".Consumers", c).ToString(), "Duplicate consumer name.");
                            snap.Consumers.Add(consumer);
                            c++;
                        }
                    }
                    else
                    {
                        Next(ref r);
                        r.Skip();
                    }
                }
                if (!named) throw Bad(path + ".Name", "Name is required.");
                if (snap.Name.Length == 0) throw Bad(path + ".Name", "A group name cannot be empty.");
                if (!names.Add(snap.Name)) throw Bad(path + ".Name", "Duplicate group name.");
                groups.Add(snap);
                g++;
            }
            return groups;
        }

        private static StreamId Id(ref Utf8JsonReader r, LazyPath path, bool allowZero)
        {
            if (r.TokenType != JsonTokenType.String || r.ValueIsEscaped) throw Bad(path.ToString(), "A stream id must be a string such as \"1733400000000-0\".");
            ReadOnlySpan<byte> text = r.ValueSpan;
            StreamId id;
            bool seqGiven;
            if (!IsCanonicalId(text) || !StreamId.TryParse(text, 0, true, false, out id, out seqGiven))
            {
                throw Bad(path.ToString(), "Invalid stream id '" + Encoding.UTF8.GetString(text) + "'.");
            }
            if (!allowZero && id == StreamId.Min) throw Bad(path.ToString(), "Stream ids must be greater than 0-0.");
            return id;
        }

        private static bool IsCanonicalId(ReadOnlySpan<byte> text)
        {
            // Envelopes carry ids as Redis prints them: digits, optionally a dash and more digits.
            if (text.Length == 0) return false;
            int dash = -1;
            for (int i = 0; i < text.Length; i++)
            {
                byte c = text[i];
                if (c == '-')
                {
                    if (dash >= 0 || i == 0 || i == text.Length - 1) return false;
                    dash = i;
                }
                else if (c < '0' || c > '9')
                {
                    return false;
                }
            }
            return true;
        }

        private static double Score(ref Utf8JsonReader r, LazyPath path)
        {
            double d;
            if (r.TokenType == JsonTokenType.Number)
            {
                if (!Double.TryParse(r.ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out d) || Double.IsInfinity(d))
                {
                    throw Bad(path.ToString(), "Score is out of range; use \"inf\" or \"-inf\" for infinities.");
                }
                return d == 0 ? 0.0 : d;
            }
            if (r.TokenType == JsonTokenType.String)
            {
                byte[] text = r.ValueIsEscaped ? Encoding.UTF8.GetBytes(r.GetString() ?? String.Empty) : r.ValueSpan.ToArray();
                if (RedisDouble.TryParseStrict(text, out d)) return d == 0 ? 0.0 : d;
                if (Encoding.UTF8.GetString(text).Trim().EndsWith("nan", StringComparison.OrdinalIgnoreCase)) throw Bad(path.ToString(), "Score cannot be nan.");
            }
            throw Bad(path.ToString(), "Score must be a number, or the string \"inf\" or \"-inf\".");
        }

        private static byte[] StringBytes(ref Utf8JsonReader r, bool base64, LazyPath path)
        {
            if (r.TokenType != JsonTokenType.String) throw Bad(path.ToString(), "Expected a string.");
            return Decode(ref r, base64, path);
        }

        private static byte[] StringBytes(ref Utf8JsonReader r, bool base64, Func<string> path)
        {
            if (r.TokenType != JsonTokenType.String) throw Bad(path(), "Expected a string.");
            return Decode(ref r, base64, new LazyPath(path()));
        }

        private static byte[] Decode(ref Utf8JsonReader r, bool base64, string prefix, int index)
        {
            return Decode(ref r, base64, new LazyPath(prefix, index));
        }

        private static byte[] Decode(ref Utf8JsonReader r, bool base64, LazyPath path)
        {
            try
            {
                if (base64)
                {
                    byte[] value;
                    if (r.TokenType == JsonTokenType.PropertyName)
                    {
                        // TryGetBytesFromBase64 reads values only; property names go through a string.
                        byte[] buffer = new byte[r.ValueSpan.Length];
                        int written;
                        if (!Convert.TryFromBase64String(r.GetString() ?? String.Empty, buffer, out written)) throw Bad(path.ToString(), "Invalid base64.");
                        Array.Resize(ref buffer, written);
                        return buffer;
                    }
                    if (!r.TryGetBytesFromBase64(out value!)) throw Bad(path.ToString(), "Invalid base64.");
                    return value;
                }
                if (!r.ValueIsEscaped) return r.ValueSpan.ToArray();
                byte[] unescaped = new byte[r.ValueSpan.Length];
                int n = r.CopyString(unescaped);
                Array.Resize(ref unescaped, n);
                return unescaped;
            }
            catch (InvalidOperationException e)
            {
                throw Bad(path.ToString(), "Invalid string: " + e.Message);
            }
            catch (FormatException)
            {
                throw Bad(path.ToString(), "Invalid base64.");
            }
        }

        private static JsonTokenType Next(ref Utf8JsonReader r)
        {
            if (!r.Read()) throw Bad("$", "The envelope ended early.");
            return r.TokenType;
        }

        private static Func<string> PropertyPathLazy(string prefix, byte[] name, bool base64)
        {
            return () => PropertyPath(prefix, name, base64);
        }

        private static string PropertyPath(string prefix, byte[] name, bool base64)
        {
            string text = base64 ? Convert.ToBase64String(name) : Encoding.UTF8.GetString(name);
            return prefix + "['" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal) + "']";
        }

        private static InvalidValueEnvelopeException Bad(string path, string problem)
        {
            return new InvalidValueEnvelopeException(path, problem);
        }

        private static byte[] CanonicalJson(ReadOnlySpan<byte> document)
        {
            try
            {
                return PepperX.Core.DataTypes.Json.JsonDocumentCodec.Canonicalize(document);
            }
            catch (PepperX.Core.DataTypes.Json.JsonParseException e)
            {
                throw Bad("$.Value", "Not a valid JSON document: " + e.Message);
            }
        }

        #endregion

        #region Private-Types

        /// <summary>
        /// A JSON path built only when a problem is reported.
        /// </summary>
        private readonly struct LazyPath
        {
            private readonly string _Prefix;
            private readonly int _Index;
            private readonly string? _Suffix;

            public LazyPath(string prefix, int index = -1, string? suffix = null)
            {
                _Prefix = prefix;
                _Index = index;
                _Suffix = suffix;
            }

            public LazyPath With(string suffix)
            {
                return new LazyPath(_Prefix, _Index, suffix);
            }

            public override string ToString()
            {
                string s = _Index >= 0 ? _Prefix + "[" + _Index.ToString(CultureInfo.InvariantCulture) + "]" : _Prefix;
                return _Suffix != null ? s + _Suffix : s;
            }
        }

        private sealed class PendingExpiry
        {
            public PendingExpiry(byte[] field, DateTime expiresUtc, string path)
            {
                Field = field;
                ExpiresUtc = expiresUtc;
                Path = path;
            }

            public byte[] Field { get; }

            public DateTime ExpiresUtc { get; }

            public string Path { get; }
        }

        #endregion
    }
}
