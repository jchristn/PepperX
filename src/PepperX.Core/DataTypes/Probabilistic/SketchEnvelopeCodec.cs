namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Text;
    using System.Text.Json;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// JSON envelope form of the probabilistic types, used by <see cref="Envelopes.ValueEnvelopeWriter"/> and
    /// <see cref="Envelopes.ValueEnvelopeReader"/>:
    /// <code>
    /// {"Type":"BloomFilter","Encoding":"Base64","Count":3,
    ///  "Parameters":{...},"Counters":{...},"Info":{"Capacity":100,...},
    ///  "Header":"&lt;base64 SCANDUMP header&gt;","Value":"&lt;base64 image&gt;"}
    /// </code>
    /// <c>Value</c> is the sketch image. For Bloom and Cuckoo filters <c>Header</c> is the <c>SCANDUMP</c> header
    /// (iterator 0) and <c>Value</c> is the concatenated data chunks, so reading uses those two and ignores
    /// <c>Parameters</c> and <c>Counters</c>; for the other types reading uses <c>Parameters</c>, <c>Counters</c>,
    /// and <c>Value</c>. <c>Info</c> is informational.
    /// </summary>
    public static class SketchEnvelopeCodec
    {
        #region Public-Methods

        /// <summary>
        /// Write the members after <c>Type</c>.
        /// </summary>
        /// <param name="writer">Writer positioned inside the envelope object.</param>
        /// <param name="envelope">Envelope.</param>
        public static void Write(Utf8JsonWriter writer, SketchEnvelope envelope)
        {
            if (writer == null) throw new ArgumentNullException(nameof(writer));
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            ProbabilisticSketch sketch = envelope.Sketch;
            writer.WriteString("Encoding", "Base64");
            writer.WriteNumber("Count", Math.Max(envelope.Count, envelope.PresentCount()));
            writer.WritePropertyName("Parameters");
            sketch.WriteParameters(writer);
            writer.WritePropertyName("Counters");
            sketch.WriteCounters(writer);
            writer.WriteStartObject("Info");
            foreach (SketchInfoField f in envelope.InfoFields())
            {
                if (f.IsNull) writer.WriteNull(f.Name);
                else if (f.IsDouble) writer.WriteNumber(f.Name, f.Double);
                else writer.WriteNumber(f.Name, f.Integer);
            }
            writer.WriteEndObject();
            if (sketch is ScalingBloomFilter sb) writer.WriteString("Header", Convert.ToBase64String(ChunkDumpCodec.EncodeBloomHeader(sb)));
            else if (sketch is CuckooFilter cf) writer.WriteString("Header", Convert.ToBase64String(ChunkDumpCodec.EncodeCuckooHeader(cf)));
            writer.WriteString("Value", Convert.ToBase64String(sketch.GetImage()));
        }

        /// <summary>
        /// Read a sketch envelope.
        /// </summary>
        /// <param name="json">Envelope JSON.</param>
        /// <param name="type">Type from the header.</param>
        /// <param name="settings">Settings, or null for the defaults.</param>
        /// <returns>Envelope.</returns>
        /// <exception cref="InvalidValueEnvelopeException">Malformed content.</exception>
        public static SketchEnvelope Read(ReadOnlySpan<byte> json, ValueTypeEnum type, ProbabilisticSettings? settings)
        {
            ProbabilisticSettings s = settings ?? ProbabilisticSettings.Default;
            using (JsonDocument doc = JsonDocument.Parse(json.ToArray()))
            {
                JsonElement root = doc.RootElement;
                JsonElement value;
                if (!root.TryGetProperty("Value", out value) || value.ValueKind != JsonValueKind.String) throw Bad("$.Value", "Value must be the base64 sketch image.");
                byte[] image = Base64(value, "$.Value");
                ProbabilisticSketch? sketch;
                if (type == ValueTypeEnum.BloomFilter || type == ValueTypeEnum.CuckooFilter)
                {
                    JsonElement header;
                    if (!root.TryGetProperty("Header", out header) || header.ValueKind != JsonValueKind.String) throw Bad("$.Header", "Header must be the base64 SCANDUMP header.");
                    byte[] h = Base64(header, "$.Header");
                    if (type == ValueTypeEnum.BloomFilter) sketch = ChunkDumpCodec.DecodeBloomHeader(h, s.MaxSketchBytes);
                    else sketch = h.Length == ChunkDumpCodec.CuckooHeaderBytes ? ChunkDumpCodec.DecodeCuckooHeader(h, s) : null;
                    if (sketch == null) throw Bad("$.Header", "The SCANDUMP header is not valid.");
                    if (sketch.ImageLength != image.Length) throw Bad("$.Value", "The data is " + image.Length + " bytes; the header describes " + sketch.ImageLength + ".");
                    sketch.LoadImage(SketchImageSource.FromBytes(image));
                }
                else
                {
                    JsonElement p;
                    JsonElement c;
                    if (!root.TryGetProperty("Parameters", out p) || p.ValueKind != JsonValueKind.Object) throw Bad("$.Parameters", "Parameters must be an object.");
                    if (!root.TryGetProperty("Counters", out c) || c.ValueKind != JsonValueKind.Object) throw Bad("$.Counters", "Counters must be an object.");
                    try
                    {
                        sketch = SketchStorage.Load(type, p.GetRawText(), c.GetRawText(), SketchImageSource.FromBytes(image), SketchPageTracker.DefaultPageSizeBytes, s);
                    }
                    catch (Exception e) when (e is FormatException || e is System.Collections.Generic.KeyNotFoundException || e is InvalidOperationException)
                    {
                        throw Bad("$.Parameters", "The sketch header is not valid: " + e.Message);
                    }
                    if (sketch.ImageLength != image.Length) throw Bad("$.Value", "The image is " + image.Length + " bytes; the header describes " + sketch.ImageLength + ".");
                }
                SketchEnvelope envelope = new SketchEnvelope(sketch);
                return envelope;
            }
        }

        /// <summary>
        /// The snapshot payload of a sketch envelope (<see cref="SketchStorage.EncodeBlob"/>).
        /// </summary>
        /// <param name="envelope">Envelope.</param>
        /// <returns>Bytes.</returns>
        public static byte[] EncodeSnapshot(SketchEnvelope envelope)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            return SketchStorage.EncodeBlob(envelope.Sketch);
        }

        /// <summary>
        /// A sketch envelope from its snapshot payload.
        /// </summary>
        /// <param name="type">Type.</param>
        /// <param name="payload">Payload.</param>
        /// <returns>Envelope.</returns>
        /// <exception cref="ExtentCorruptException">Invalid payload.</exception>
        public static SketchEnvelope DecodeSnapshot(ValueTypeEnum type, byte[] payload)
        {
            try
            {
                return new SketchEnvelope(SketchStorage.DecodeBlob(type, payload, null));
            }
            catch (Exception e) when (e is FormatException || e is System.Collections.Generic.KeyNotFoundException || e is InvalidOperationException || e is JsonException)
            {
                throw new ExtentCorruptException("Invalid " + type + " in value snapshot: " + e.Message);
            }
        }

        #endregion

        #region Private-Methods

        private static byte[] Base64(JsonElement e, string path)
        {
            byte[]? bytes;
            if (!e.TryGetBytesFromBase64(out bytes) || bytes == null) throw Bad(path, "Not valid base64.");
            return bytes;
        }

        private static InvalidValueEnvelopeException Bad(string path, string problem)
        {
            return new InvalidValueEnvelopeException(path, problem);
        }

        #endregion
    }
}
