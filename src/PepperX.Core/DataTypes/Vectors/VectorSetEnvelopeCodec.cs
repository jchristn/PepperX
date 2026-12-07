namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Text.Json;
    using System.Text.Unicode;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Converts vector sets to and from <see cref="VectorSetEnvelope"/>, and reads and writes the envelope's
    /// type-specific JSON members for <see cref="Envelopes.ValueEnvelopeReader"/> and
    /// <see cref="Envelopes.ValueEnvelopeWriter"/>.
    /// </summary>
    public static class VectorSetEnvelopeCodec
    {
        #region Public-Methods

        /// <summary>
        /// The envelope of a set, elements in byte order, with both the reported vectors and the stored form.
        /// </summary>
        /// <param name="set">Set.</param>
        /// <returns>Envelope.</returns>
        public static VectorSetEnvelope ToEnvelope(VectorSet set)
        {
            if (set == null) throw new ArgumentNullException(nameof(set));
            VectorSetEnvelope envelope = new VectorSetEnvelope
            {
                Dimensions = set.Dimension,
                Quantization = set.Quantization,
                M = set.M,
                ProjectionInputDimension = set.ProjectionInputDimension
            };
            foreach (byte[] element in set.Elements())
            {
                HnswNode? node;
                set.TryGet(element, out node);
                envelope.Entries.Add(new VectorSetEntry
                {
                    Element = node!.Element,
                    Vector = set.Graph.GetVector(node),
                    Attributes = node.Attributes,
                    Quants = node.Vector,
                    L2 = node.L2,
                    Range = node.QuantsRange,
                    NodeId = node.Id,
                    Level = node.Level
                });
            }
            envelope.Count = envelope.Entries.Count;
            return envelope;
        }

        /// <summary>
        /// Build a set from an envelope. Entries with a stored form (snapshots) are restored exactly, oldest node
        /// first; others (JSON envelopes) are inserted in envelope order, quantizing their vectors again.
        /// </summary>
        /// <param name="envelope">Envelope.</param>
        /// <param name="seed">Seed for the graph, or null.</param>
        /// <returns>Set, or null when the envelope has no elements (a vector set cannot be empty).</returns>
        public static VectorSet? FromEnvelope(VectorSetEnvelope envelope, int? seed = null)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            if (envelope.Entries.Count == 0) return null;
            VectorSet set = new VectorSet(envelope.Dimensions, envelope.Quantization, envelope.M, envelope.ProjectionInputDimension, seed);
            List<VectorSetEntry> stored = new List<VectorSetEntry>();
            foreach (VectorSetEntry e in envelope.Entries)
            {
                if (e.Quants != null && e.Quants.Length == set.Graph.QuantBytes) stored.Add(e);
                else set.Upsert(e.Vector, e.Element, e.Attributes, HnswGraph.DefaultEfConstruction);
            }
            stored.Sort((a, b) => a.NodeId.CompareTo(b.NodeId));
            foreach (VectorSetEntry e in stored)
            {
                if (set.Contains(e.Element)) continue;
                set.AddStored(e.Element, e.Quants!, e.L2, e.Range, e.NodeId, e.Level ?? -1, e.Attributes, HnswGraph.DefaultEfConstruction);
            }
            return set;
        }

        /// <summary>
        /// Strings of the envelope that decide its <c>Encoding</c>: elements and non-JSON attributes.
        /// </summary>
        /// <param name="envelope">Envelope.</param>
        /// <returns>Byte strings.</returns>
        public static IEnumerable<byte[]> Strings(VectorSetEnvelope envelope)
        {
            foreach (VectorSetEntry e in envelope.Entries)
            {
                yield return e.Element;
                if (e.Attributes != null && !IsJson(e.Attributes)) yield return e.Attributes;
            }
        }

        /// <summary>
        /// Write the members after <c>Count</c>: <c>Dimensions</c>, <c>Quantization</c>, <c>M</c>,
        /// <c>ProjectionInputDimension</c> (when non-zero), and <c>Value</c>.
        /// </summary>
        /// <param name="w">Writer.</param>
        /// <param name="envelope">Envelope.</param>
        /// <param name="base64">Whether strings are base64.</param>
        public static void WriteBody(Utf8JsonWriter w, VectorSetEnvelope envelope, bool base64)
        {
            w.WriteNumber("Dimensions", envelope.Dimensions);
            w.WriteString("Quantization", VectorQuantizer.OptionName(envelope.Quantization));
            w.WriteNumber("M", envelope.M);
            if (envelope.ProjectionInputDimension != 0) w.WriteNumber("ProjectionInputDimension", envelope.ProjectionInputDimension);
            w.WriteStartArray("Value");
            foreach (VectorSetEntry e in envelope.Entries)
            {
                w.WriteStartObject();
                w.WriteString("Element", Text(e.Element, base64));
                w.WriteStartArray("Vector");
                foreach (float f in e.Vector)
                {
                    if (Single.IsFinite(f)) w.WriteRawValue(FloatText(f), skipInputValidation: true);
                    else w.WriteStringValue(Single.IsNaN(f) ? "nan" : (f > 0 ? "inf" : "-inf"));
                }
                w.WriteEndArray();
                if (e.Attributes != null)
                {
                    if (IsJson(e.Attributes))
                    {
                        w.WritePropertyName("Attributes");
                        w.WriteRawValue(e.Attributes, skipInputValidation: false);
                    }
                    else
                    {
                        w.WriteString("AttributesText", Text(e.Attributes, base64));
                    }
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }

        /// <summary>
        /// Whether a top-level envelope property belongs to vector sets (other than <c>Value</c>).
        /// </summary>
        /// <param name="r">Reader positioned on the property name.</param>
        /// <returns>True for <c>Dimensions</c>, <c>Quantization</c>, <c>M</c>, <c>ProjectionInputDimension</c>.</returns>
        public static bool IsHeaderProperty(ref Utf8JsonReader r)
        {
            return r.ValueTextEquals("Dimensions") || r.ValueTextEquals("Quantization") || r.ValueTextEquals("M") || r.ValueTextEquals("ProjectionInputDimension");
        }

        /// <summary>
        /// Read a top-level property recognized by <see cref="IsHeaderProperty"/>.
        /// </summary>
        /// <param name="r">Reader positioned on the property name; left on its value.</param>
        /// <param name="envelope">Envelope to fill.</param>
        public static void ReadHeaderProperty(ref Utf8JsonReader r, VectorSetEnvelope envelope)
        {
            if (r.ValueTextEquals("Quantization"))
            {
                r.Read();
                VectorQuantizationEnum q;
                if (r.TokenType != JsonTokenType.String || !VectorQuantizer.TryParseOptionName(r.GetString(), out q))
                {
                    throw Bad("$.Quantization", "Quantization must be \"Q8\", \"BIN\", or \"NOQUANT\".");
                }
                envelope.Quantization = q;
                return;
            }

            string name = r.GetString() ?? String.Empty;
            r.Read();
            int value;
            if (r.TokenType != JsonTokenType.Number || !r.TryGetInt32(out value)) throw Bad("$." + name, name + " must be an integer.");
            switch (name)
            {
                case "Dimensions":
                    if (value < 1 || value > VectorSetCommandParser.MaxDimension) throw Bad("$.Dimensions", "Dimensions must be 1 to " + VectorSetCommandParser.MaxDimension + ".");
                    envelope.Dimensions = value;
                    break;
                case "M":
                    if (value < HnswGraph.MinM || value > HnswGraph.MaxM) throw Bad("$.M", "M must be " + HnswGraph.MinM + " to " + HnswGraph.MaxM + ".");
                    envelope.M = value;
                    break;
                default:
                    if (value < 0 || value > VectorSetCommandParser.MaxDimension) throw Bad("$.ProjectionInputDimension", "ProjectionInputDimension must be 0 to " + VectorSetCommandParser.MaxDimension + ".");
                    envelope.ProjectionInputDimension = value;
                    break;
            }
        }

        /// <summary>
        /// Read <c>Value</c>: an array of <c>{ "Element", "Vector", "Attributes" | "AttributesText" }</c>.
        /// </summary>
        /// <param name="r">Reader positioned on the array start; left on its end.</param>
        /// <param name="json">The whole envelope (for raw attribute slices).</param>
        /// <param name="base64">Whether strings are base64.</param>
        /// <param name="envelope">Envelope to fill.</param>
        public static void ReadValue(ref Utf8JsonReader r, ReadOnlySpan<byte> json, bool base64, VectorSetEnvelope envelope)
        {
            if (r.TokenType != JsonTokenType.StartArray) throw Bad("$.Value", "A VectorSet value must be an array of { \"Element\", \"Vector\", \"Attributes\" } objects.");
            int index = 0;
            while (r.Read() && r.TokenType != JsonTokenType.EndArray)
            {
                string path = "$.Value[" + index.ToString(CultureInfo.InvariantCulture) + "]";
                if (r.TokenType != JsonTokenType.StartObject) throw Bad(path, "Each element must be an object.");
                VectorSetEntry entry = new VectorSetEntry();
                bool sawElement = false;
                bool sawVector = false;
                while (r.Read() && r.TokenType == JsonTokenType.PropertyName)
                {
                    if (r.ValueTextEquals("Element"))
                    {
                        r.Read();
                        entry.Element = StringBytes(ref r, base64, path + ".Element");
                        sawElement = true;
                    }
                    else if (r.ValueTextEquals("Vector"))
                    {
                        r.Read();
                        entry.Vector = ReadVector(ref r, path + ".Vector");
                        sawVector = true;
                    }
                    else if (r.ValueTextEquals("Attributes"))
                    {
                        r.Read();
                        int start = (int)r.TokenStartIndex;
                        r.Skip();
                        int end = (int)r.BytesConsumed;
                        entry.Attributes = json.Slice(start, end - start).ToArray();
                    }
                    else if (r.ValueTextEquals("AttributesText"))
                    {
                        r.Read();
                        entry.Attributes = StringBytes(ref r, base64, path + ".AttributesText");
                    }
                    else
                    {
                        throw Bad(path + "." + (r.GetString() ?? String.Empty), "Unknown member.");
                    }
                }
                if (!sawElement) throw Bad(path + ".Element", "Element is required.");
                if (!sawVector) throw Bad(path + ".Vector", "Vector is required.");
                envelope.Entries.Add(entry);
                index++;
            }
        }

        /// <summary>
        /// Check a read envelope: dimensions given, every vector of that dimension, no duplicate elements.
        /// </summary>
        /// <param name="envelope">Envelope.</param>
        public static void Validate(VectorSetEnvelope envelope)
        {
            if (envelope.Dimensions < 1) throw Bad("$.Dimensions", "Dimensions is required.");
            if (envelope.ProjectionInputDimension != 0 && envelope.ProjectionInputDimension < envelope.Dimensions)
            {
                throw Bad("$.ProjectionInputDimension", "ProjectionInputDimension must be at least Dimensions.");
            }
            HashSet<byte[]> seen = new HashSet<byte[]>(ByteOrder.Instance);
            for (int i = 0; i < envelope.Entries.Count; i++)
            {
                VectorSetEntry e = envelope.Entries[i];
                string path = "$.Value[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                if (e.Vector.Length != envelope.Dimensions) throw Bad(path + ".Vector", "The vector must have " + envelope.Dimensions + " components.");
                if (!seen.Add(e.Element)) throw Bad(path + ".Element", "Duplicate element.");
            }
        }

        /// <summary>
        /// Text of a vector component: the shortest text that reads back as the same float.
        /// </summary>
        /// <param name="value">Finite value.</param>
        /// <returns>JSON number text.</returns>
        public static string FloatText(float value)
        {
            if (value == 0) return "0";
            return value.ToString("R", CultureInfo.InvariantCulture).Replace("E", "e", StringComparison.Ordinal);
        }

        #endregion

        #region Private-Methods

        private static float[] ReadVector(ref Utf8JsonReader r, string path)
        {
            if (r.TokenType != JsonTokenType.StartArray) throw Bad(path, "Vector must be an array of numbers.");
            List<float> values = new List<float>();
            while (r.Read() && r.TokenType != JsonTokenType.EndArray)
            {
                if (r.TokenType == JsonTokenType.Number)
                {
                    double d;
                    if (!r.TryGetDouble(out d)) throw Bad(path, "Invalid number.");
                    values.Add((float)d);
                }
                else if (r.TokenType == JsonTokenType.String && (r.ValueTextEquals("inf") || r.ValueTextEquals("-inf") || r.ValueTextEquals("nan")))
                {
                    if (r.ValueTextEquals("inf")) values.Add(Single.PositiveInfinity);
                    else if (r.ValueTextEquals("-inf")) values.Add(Single.NegativeInfinity);
                    else values.Add(Single.NaN);
                }
                else
                {
                    throw Bad(path, "Vector components must be numbers.");
                }
            }
            if (values.Count > VectorSetCommandParser.MaxDimension) throw Bad(path, "Too many components.");
            return values.ToArray();
        }

        private static byte[] StringBytes(ref Utf8JsonReader r, bool base64, string path)
        {
            if (r.TokenType != JsonTokenType.String) throw Bad(path, "Must be a string.");
            string text = r.GetString() ?? String.Empty;
            if (!base64) return Encoding.UTF8.GetBytes(text);
            try
            {
                return Convert.FromBase64String(text);
            }
            catch (FormatException)
            {
                throw Bad(path, "Invalid base64.");
            }
        }

        private static string Text(byte[] value, bool base64)
        {
            return base64 ? Convert.ToBase64String(value) : Encoding.UTF8.GetString(value);
        }

        private static bool IsJson(byte[] value)
        {
            if (value.Length == 0 || !Utf8.IsValid(value)) return false;
            try
            {
                Utf8JsonReader r = new Utf8JsonReader(value, new JsonReaderOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
                while (r.Read())
                {
                }
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static InvalidValueEnvelopeException Bad(string path, string problem)
        {
            return new InvalidValueEnvelopeException(path, problem);
        }

        #endregion
    }
}
