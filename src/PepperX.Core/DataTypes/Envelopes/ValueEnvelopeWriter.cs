namespace PepperX.Core.DataTypes.Envelopes
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Text.Encodings.Web;
    using System.Text.Json;
    using System.Text.Unicode;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Enums;

    /// <summary>
    /// Writes the JSON envelope of a structured value (<c>application/vnd.pepperx.value+json</c>). The writer
    /// renders exactly the members present, in the order given (use <see cref="ValueEnvelopePager"/> first), so
    /// the same input always gives the same bytes and therefore the same ETag.
    /// </summary>
    public static class ValueEnvelopeWriter
    {
        #region Private-Members

        private static readonly JsonWriterOptions _Options = new JsonWriterOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Indented = false,
            SkipValidation = false
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Write an envelope.
        /// </summary>
        /// <param name="envelope">Envelope (members already ordered and paged).</param>
        /// <returns>UTF-8 JSON.</returns>
        public static byte[] Write(ValueEnvelope envelope)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            using (MemoryStream ms = new MemoryStream())
            {
                using (Utf8JsonWriter w = new Utf8JsonWriter(ms, _Options))
                {
                    w.WriteStartObject();
                    w.WriteString("Type", envelope.ValueType.ToString());

                    if (envelope is JsonEnvelope json)
                    {
                        w.WritePropertyName("Value");
                        w.WriteRawValue(PepperX.Core.DataTypes.Json.JsonDocumentCodec.Canonicalize(json.Document), skipInputValidation: false);
                        w.WriteEndObject();
                        w.Flush();
                        return ms.ToArray();
                    }

                    if (envelope is PepperX.Core.DataTypes.Probabilistic.SketchEnvelope sketch)
                    {
                        PepperX.Core.DataTypes.Probabilistic.SketchEnvelopeCodec.Write(w, sketch);
                        w.WriteEndObject();
                        w.Flush();
                        return ms.ToArray();
                    }

                    if (envelope is TimeSeriesEnvelope series)
                    {
                        TimeSeriesEnvelopeCodec.WriteJson(w, series);
                        w.WriteEndObject();
                        w.Flush();
                        return ms.ToArray();
                    }

                    bool base64 = NeedsBase64(envelope);
                    w.WriteString("Encoding", base64 ? nameof(ValueEnvelopeEncodingEnum.Base64) : nameof(ValueEnvelopeEncodingEnum.Utf8));
                    w.WriteNumber("Count", Math.Max(envelope.Count, envelope.PresentCount()));
                    if (envelope.Truncated) w.WriteBoolean("Truncated", true);

                    switch (envelope)
                    {
                        case HashEnvelope h:
                            WriteHash(w, h, base64);
                            break;
                        case ListEnvelope l:
                            w.WriteStartArray("Value");
                            foreach (byte[] e in l.Elements) WriteBytes(w, e, base64);
                            w.WriteEndArray();
                            break;
                        case SetEnvelope s:
                            w.WriteStartArray("Value");
                            foreach (byte[] m in s.Members) WriteBytes(w, m, base64);
                            w.WriteEndArray();
                            WriteMemberExpiries(w, s, base64);
                            break;
                        case SortedSetEnvelope z:
                            w.WriteStartArray("Value");
                            foreach (SortedSetEntry e in z.Entries)
                            {
                                w.WriteStartObject();
                                w.WritePropertyName("Member");
                                WriteBytes(w, e.Member, base64);
                                w.WritePropertyName("Score");
                                WriteScore(w, e.Score);
                                w.WriteEndObject();
                            }
                            w.WriteEndArray();
                            break;
                        case StreamEnvelope x:
                            WriteStream(w, x, base64);
                            break;
                        case PepperX.Core.DataTypes.Vectors.VectorSetEnvelope v:
                            PepperX.Core.DataTypes.Vectors.VectorSetEnvelopeCodec.WriteBody(w, v, base64);
                            break;
                        default:
                            throw new NotSupportedException("No envelope writer for " + envelope.ValueType + ".");
                    }

                    w.WriteEndObject();
                }
                return ms.ToArray();
            }
        }

        /// <summary>
        /// Text of a score as the envelope writes it: the shortest round-trip JSON number, or the strings
        /// <c>inf</c> and <c>-inf</c>.
        /// </summary>
        /// <param name="score">Score.</param>
        /// <returns>JSON number text, or <c>inf</c> or <c>-inf</c>.</returns>
        public static string ScoreText(double score)
        {
            if (Double.IsPositiveInfinity(score)) return "inf";
            if (Double.IsNegativeInfinity(score)) return "-inf";
            if (Double.IsNaN(score)) throw new ArgumentOutOfRangeException(nameof(score), "NaN is not a valid score.");
            if (score == 0) return "0";
            return score.ToString("R", CultureInfo.InvariantCulture).Replace("E", "e", StringComparison.Ordinal);
        }

        /// <summary>
        /// Text of a field expiry: ISO 8601 UTC with milliseconds.
        /// </summary>
        /// <param name="utc">UTC time.</param>
        /// <returns>Text such as <c>2026-12-06T00:00:00.000Z</c>.</returns>
        public static string TimeText(DateTime utc)
        {
            return DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        }

        #endregion

        #region Private-Methods

        private static void WriteHash(Utf8JsonWriter w, HashEnvelope h, bool base64)
        {
            w.WriteStartObject("Value");
            foreach (HashFieldEntry f in h.Fields)
            {
                w.WritePropertyName(Text(f.Field, base64));
                WriteBytes(w, f.Value, base64);
            }
            w.WriteEndObject();

            bool any = false;
            foreach (HashFieldEntry f in h.Fields)
            {
                if (!f.ExpiresUtc.HasValue) continue;
                if (!any)
                {
                    w.WriteStartObject("FieldExpiresUtc");
                    any = true;
                }
                w.WriteString(Text(f.Field, base64), TimeText(f.ExpiresUtc.Value));
            }
            if (any) w.WriteEndObject();
        }

        private static void WriteMemberExpiries(Utf8JsonWriter w, SetEnvelope s, bool base64)
        {
            if (s.MemberExpiries.Count == 0) return;
            List<SetMemberExpiry> ordered = new List<SetMemberExpiry>(s.MemberExpiries);
            ordered.Sort((a, b) => ByteOrder.Instance.Compare(a.Member, b.Member));
            w.WriteStartObject("MemberExpiresUtc");
            foreach (SetMemberExpiry e in ordered) w.WriteString(Text(e.Member, base64), TimeText(e.ExpiresUtc));
            w.WriteEndObject();
        }

        private static void WriteStream(Utf8JsonWriter w, StreamEnvelope x, bool base64)
        {
            w.WriteString("LastId", x.LastId.ToString());
            w.WriteStartArray("Value");
            foreach (StreamEntry e in x.Entries)
            {
                w.WriteStartObject();
                w.WriteString("Id", e.Id.ToString());
                w.WriteStartArray("Fields");
                foreach (byte[] f in e.Fields) WriteBytes(w, f, base64);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();

            if (x.Groups.Count == 0) return;
            w.WriteStartArray("Groups");
            foreach (StreamGroupSnapshot g in x.Groups)
            {
                w.WriteStartObject();
                w.WritePropertyName("Name");
                WriteBytes(w, g.Name, base64);
                w.WriteString("LastDeliveredId", g.LastDeliveredId.ToString());
                if (g.EntriesRead.HasValue) w.WriteNumber("EntriesRead", g.EntriesRead.Value);
                else w.WriteNull("EntriesRead");
                w.WriteStartArray("Consumers");
                foreach (byte[] c in g.Consumers) WriteBytes(w, c, base64);
                w.WriteEndArray();
                w.WriteNumber("Pending", g.Pending);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }

        private static void WriteScore(Utf8JsonWriter w, double score)
        {
            string text = ScoreText(score);
            if (Double.IsInfinity(score)) w.WriteStringValue(text);
            else w.WriteRawValue(text, skipInputValidation: true);
        }

        private static void WriteBytes(Utf8JsonWriter w, byte[] value, bool base64)
        {
            if (base64) w.WriteStringValue(Convert.ToBase64String(value));
            else w.WriteStringValue(System.Text.Encoding.UTF8.GetString(value));
        }

        private static string Text(byte[] value, bool base64)
        {
            return base64 ? Convert.ToBase64String(value) : System.Text.Encoding.UTF8.GetString(value);
        }

        private static bool NeedsBase64(ValueEnvelope envelope)
        {
            foreach (byte[] b in Strings(envelope))
            {
                if (!Utf8.IsValid(b)) return true;
            }
            return false;
        }

        private static IEnumerable<byte[]> Strings(ValueEnvelope envelope)
        {
            switch (envelope)
            {
                case HashEnvelope h:
                    foreach (HashFieldEntry f in h.Fields)
                    {
                        yield return f.Field;
                        yield return f.Value;
                    }
                    break;
                case ListEnvelope l:
                    foreach (byte[] e in l.Elements) yield return e;
                    break;
                case SetEnvelope s:
                    foreach (byte[] m in s.Members) yield return m;
                    break;
                case SortedSetEnvelope z:
                    foreach (SortedSetEntry e in z.Entries) yield return e.Member;
                    break;
                case StreamEnvelope x:
                    foreach (StreamEntry e in x.Entries)
                    {
                        foreach (byte[] f in e.Fields) yield return f;
                    }
                    foreach (StreamGroupSnapshot g in x.Groups)
                    {
                        yield return g.Name;
                        foreach (byte[] c in g.Consumers) yield return c;
                    }
                    break;
                case PepperX.Core.DataTypes.Vectors.VectorSetEnvelope v:
                    foreach (byte[] b in PepperX.Core.DataTypes.Vectors.VectorSetEnvelopeCodec.Strings(v)) yield return b;
                    break;
            }
        }

        #endregion
    }
}
