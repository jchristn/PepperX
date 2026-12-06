namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Nodes;

    /// <summary>
    /// A probabilistic sketch (Bloom filter, Cuckoo filter, Count-min sketch, Top-K, or t-digest). Sketches are
    /// opaque: <see cref="Data"/> is base64 of the sketch, readable only by writing it back. <see cref="Info"/> is
    /// informational. Writing a sketch envelope sends the envelope exactly as it was read, so read one to copy or
    /// restore it.
    /// </summary>
    public abstract class SketchValue : ValueEnvelope
    {
        #region Public-Members

        /// <summary>The sketch's creation parameters, for example <c>K</c> and <c>Width</c> for Top-K.</summary>
        public Dictionary<string, JsonElement> Parameters
        {
            get
            {
                return _Parameters;
            }
            set
            {
                _Parameters = value ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            }
        }

        /// <summary>The sketch's counters as read, or null.</summary>
        public JsonElement? Counters { get; set; } = null;

        /// <summary>The sketch's info fields (the <c>*.INFO</c> reply), informational.</summary>
        public Dictionary<string, JsonElement> Info
        {
            get
            {
                return _Info;
            }
            set
            {
                _Info = value ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            }
        }

        /// <summary>Base64 of the sketch header, for the filter types; otherwise null.</summary>
        public string? Header { get; set; } = null;

        /// <summary>Base64 of the sketch data.</summary>
        public string? Data { get; set; } = null;

        #endregion

        #region Private-Members

        private Dictionary<string, JsonElement> _Parameters = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        private Dictionary<string, JsonElement> _Info = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        #endregion

        #region Public-Methods

        /// <summary>
        /// The envelope exactly as read, so a sketch round-trips unchanged; for a sketch built in code, its fields.
        /// </summary>
        /// <returns>The envelope object.</returns>
        public override JsonObject ToJson()
        {
            if (Raw.HasValue)
            {
                JsonObject? copy = JsonNode.Parse(Raw.Value.GetRawText()) as JsonObject;
                if (copy != null) return copy;
            }
            return base.ToJson();
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Read a numeric parameter.
        /// </summary>
        /// <param name="map">Parameters or info.</param>
        /// <param name="name">Field name.</param>
        /// <returns>The number, or null.</returns>
        protected static double? Number(Dictionary<string, JsonElement> map, string name)
        {
            if (map.TryGetValue(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number) return value.GetDouble();
            return null;
        }

        /// <inheritdoc/>
        protected override void ReadBody(JsonElement json)
        {
            _Parameters = EnvelopeJson.ElementMap(json, "Parameters");
            _Info = EnvelopeJson.ElementMap(json, "Info");
            Counters = EnvelopeJson.TryGet(json, "Counters", out JsonElement counters) ? counters.Clone() : null;
            Header = EnvelopeJson.String(json, "Header");
            Data = EnvelopeJson.String(json, "Value");
        }

        /// <inheritdoc/>
        protected override void WriteBody(JsonObject obj)
        {
            if (String.IsNullOrEmpty(Encoding)) obj["Encoding"] = "Base64";
            JsonObject parameters = new JsonObject();
            foreach (KeyValuePair<string, JsonElement> parameter in _Parameters) parameters[parameter.Key] = EnvelopeJson.Node(parameter.Value);
            obj["Parameters"] = parameters;
            if (Counters.HasValue) obj["Counters"] = EnvelopeJson.Node(Counters.Value);
            if (!String.IsNullOrEmpty(Header)) obj["Header"] = Header;
            obj["Value"] = Data;
        }

        #endregion
    }
}
