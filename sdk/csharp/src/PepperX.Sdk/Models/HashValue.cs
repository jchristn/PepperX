namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Nodes;

    /// <summary>
    /// A hash: fields and values, in field byte order on read, with optional per-field expiry.
    /// </summary>
    public class HashValue : ValueEnvelope
    {
        #region Public-Members

        /// <inheritdoc/>
        public override ValueTypeEnum Type
        {
            get
            {
                return ValueTypeEnum.Hash;
            }
        }

        /// <summary>Fields and values.</summary>
        public Dictionary<string, string> Fields
        {
            get
            {
                return _Fields;
            }
            set
            {
                _Fields = value ?? new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }

        /// <summary>Per-field expiry (UTC) for fields that have one.</summary>
        public Dictionary<string, DateTime> FieldExpiresUtc
        {
            get
            {
                return _FieldExpiresUtc;
            }
            set
            {
                _FieldExpiresUtc = value ?? new Dictionary<string, DateTime>(StringComparer.Ordinal);
            }
        }

        #endregion

        #region Private-Members

        private Dictionary<string, string> _Fields = new Dictionary<string, string>(StringComparer.Ordinal);
        private Dictionary<string, DateTime> _FieldExpiresUtc = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty hash.
        /// </summary>
        public HashValue()
        {
        }

        /// <summary>
        /// Instantiate a hash from fields.
        /// </summary>
        /// <param name="fields">Fields and values.</param>
        public HashValue(IDictionary<string, string> fields)
        {
            if (fields != null)
            {
                foreach (KeyValuePair<string, string> field in fields) _Fields[field.Key] = field.Value;
            }
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override void ReadBody(JsonElement json)
        {
            if (EnvelopeJson.TryGet(json, "Value", out JsonElement value) && value.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in value.EnumerateObject())
                {
                    _Fields[property.Name] = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() ?? String.Empty : property.Value.GetRawText();
                }
            }

            if (EnvelopeJson.TryGet(json, "FieldExpiresUtc", out JsonElement expiries) && expiries.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in expiries.EnumerateObject())
                {
                    DateTime? parsed = TimestampHelper.Parse(property.Value.GetString());
                    if (parsed.HasValue) _FieldExpiresUtc[property.Name] = parsed.Value;
                }
            }
        }

        /// <inheritdoc/>
        protected override void WriteBody(JsonObject obj)
        {
            JsonObject value = new JsonObject();
            foreach (KeyValuePair<string, string> field in _Fields) value[field.Key] = field.Value;
            obj["Value"] = value;

            if (_FieldExpiresUtc.Count > 0)
            {
                JsonObject expiries = new JsonObject();
                foreach (KeyValuePair<string, DateTime> expiry in _FieldExpiresUtc) expiries[expiry.Key] = EnvelopeJson.FormatTime(expiry.Value);
                obj["FieldExpiresUtc"] = expiries;
            }
        }

        #endregion
    }
}
