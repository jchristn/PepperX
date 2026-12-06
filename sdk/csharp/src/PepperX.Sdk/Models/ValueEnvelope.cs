namespace PepperX.Sdk.Models
{
    using System;
    using System.Text.Json;
    using System.Text.Json.Nodes;

    /// <summary>
    /// The JSON envelope of a structured value: what a read of a hash, list, set, sorted set, stream, JSON document,
    /// sketch, time series, or vector set returns, and what a write sends with
    /// <c>Content-Type: application/vnd.pepperx.value+json</c> to create or replace the value. Use the typed
    /// subclasses (<see cref="HashValue"/>, <see cref="SortedSetValue"/>, and so on); <see cref="Parse(JsonElement)"/>
    /// picks the right one from the envelope's <c>Type</c>.
    /// </summary>
    public abstract class ValueEnvelope
    {
        #region Public-Members

        /// <summary>
        /// The envelope content type.
        /// </summary>
        public const string ContentType = "application/vnd.pepperx.value+json";

        /// <summary>The value type this envelope carries.</summary>
        public abstract ValueTypeEnum Type { get; }

        /// <summary>
        /// <c>Utf8</c>, or <c>Base64</c> when the value holds binary data and every string inside it is base64. Null
        /// on write means UTF-8 text.
        /// </summary>
        public string? Encoding { get; set; } = null;

        /// <summary>Total member count on read, even when the body is paged or truncated. Ignored on write.</summary>
        public long Count { get; set; } = 0;

        /// <summary>True on read when the server truncated the members at its render limit. Ignored on write.</summary>
        public bool Truncated { get; set; } = false;

        /// <summary>The envelope as received, or null for an envelope built in code.</summary>
        public JsonElement? Raw { get; protected set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Parse an envelope into its typed subclass.
        /// </summary>
        /// <param name="json">The envelope JSON object.</param>
        /// <returns>The typed envelope.</returns>
        /// <exception cref="FormatException">The JSON is not an envelope or names an unknown type.</exception>
        public static ValueEnvelope Parse(JsonElement json)
        {
            if (json.ValueKind != JsonValueKind.Object) throw new FormatException("A value envelope must be a JSON object.");
            string? typeName = EnvelopeJson.String(json, "Type");
            if (String.IsNullOrEmpty(typeName) || Char.IsDigit(typeName[0]) || !Enum.TryParse(typeName, false, out ValueTypeEnum type))
            {
                throw new FormatException("Unknown value envelope type '" + typeName + "'.");
            }

            ValueEnvelope envelope = Create(type);
            envelope.Raw = json.Clone();
            envelope.Encoding = EnvelopeJson.String(json, "Encoding");
            envelope.Count = EnvelopeJson.Long(json, "Count") ?? 0;
            envelope.Truncated = EnvelopeJson.Bool(json, "Truncated");
            envelope.ReadBody(json);
            return envelope;
        }

        /// <summary>
        /// Parse an envelope from JSON text.
        /// </summary>
        /// <param name="json">The envelope JSON text.</param>
        /// <returns>The typed envelope.</returns>
        /// <exception cref="FormatException">The JSON is not an envelope or names an unknown type.</exception>
        public static ValueEnvelope Parse(string json)
        {
            if (String.IsNullOrEmpty(json)) throw new ArgumentNullException(nameof(json));
            using (JsonDocument doc = JsonDocument.Parse(json))
            {
                return Parse(doc.RootElement);
            }
        }

        /// <summary>
        /// Create an empty envelope of a type.
        /// </summary>
        /// <param name="type">The value type.</param>
        /// <returns>An empty typed envelope.</returns>
        /// <exception cref="ArgumentException">The type is <see cref="ValueTypeEnum.String"/>, which has no envelope.</exception>
        public static ValueEnvelope Create(ValueTypeEnum type)
        {
            switch (type)
            {
                case ValueTypeEnum.Hash: return new HashValue();
                case ValueTypeEnum.List: return new ListValue();
                case ValueTypeEnum.Set: return new SetValue();
                case ValueTypeEnum.SortedSet: return new SortedSetValue();
                case ValueTypeEnum.Stream: return new StreamValue();
                case ValueTypeEnum.Json: return new JsonDocumentValue();
                case ValueTypeEnum.BloomFilter: return new BloomFilterValue();
                case ValueTypeEnum.CuckooFilter: return new CuckooFilterValue();
                case ValueTypeEnum.CountMinSketch: return new CountMinSketchValue();
                case ValueTypeEnum.TopK: return new TopKValue();
                case ValueTypeEnum.TDigest: return new TDigestValue();
                case ValueTypeEnum.TimeSeries: return new TimeSeriesValue();
                case ValueTypeEnum.VectorSet: return new VectorSetValue();
                default: throw new ArgumentException("A String has no envelope; write it as bytes.", nameof(type));
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the envelope JSON to send on a write.
        /// </summary>
        /// <returns>The envelope object.</returns>
        public virtual JsonObject ToJson()
        {
            JsonObject obj = new JsonObject();
            obj["Type"] = Type.ToString();
            if (!String.IsNullOrEmpty(Encoding)) obj["Encoding"] = Encoding;
            WriteBody(obj);
            return obj;
        }

        /// <summary>
        /// Build the envelope JSON text to send on a write.
        /// </summary>
        /// <returns>JSON text.</returns>
        public string ToJsonString()
        {
            return ToJson().ToJsonString();
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Read the type-specific members from a received envelope.
        /// </summary>
        /// <param name="json">The envelope object.</param>
        protected abstract void ReadBody(JsonElement json);

        /// <summary>
        /// Write the type-specific members of the envelope.
        /// </summary>
        /// <param name="obj">The envelope object, with <c>Type</c> and <c>Encoding</c> already set.</param>
        protected abstract void WriteBody(JsonObject obj);

        #endregion
    }
}
