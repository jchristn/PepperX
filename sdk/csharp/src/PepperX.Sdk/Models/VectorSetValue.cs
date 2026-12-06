namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Nodes;

    /// <summary>
    /// A vector set: elements with vectors and attributes. Writing an envelope quantizes again.
    /// </summary>
    public class VectorSetValue : ValueEnvelope
    {
        #region Public-Members

        /// <inheritdoc/>
        public override ValueTypeEnum Type
        {
            get
            {
                return ValueTypeEnum.VectorSet;
            }
        }

        /// <summary>Vector dimensions.</summary>
        public int Dimensions { get; set; } = 0;

        /// <summary>Quantization: <c>Q8</c> (default), <c>NOQUANT</c>, or <c>BIN</c>; null for the default.</summary>
        public string? Quantization { get; set; } = null;

        /// <summary>HNSW links per node, or null for the default.</summary>
        public int? M { get; set; } = null;

        /// <summary>Elements.</summary>
        public List<VectorElement> Elements
        {
            get
            {
                return _Elements;
            }
            set
            {
                _Elements = value ?? new List<VectorElement>();
            }
        }

        #endregion

        #region Private-Members

        private List<VectorElement> _Elements = new List<VectorElement>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty vector set.
        /// </summary>
        public VectorSetValue()
        {
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override void ReadBody(JsonElement json)
        {
            Dimensions = (int)(EnvelopeJson.Long(json, "Dimensions") ?? 0);
            Quantization = EnvelopeJson.String(json, "Quantization");
            long? m = EnvelopeJson.Long(json, "M");
            M = m.HasValue ? (int)m.Value : null;

            if (!EnvelopeJson.TryGet(json, "Value", out JsonElement value) || value.ValueKind != JsonValueKind.Array) return;
            foreach (JsonElement item in value.EnumerateArray())
            {
                List<float> vector = new List<float>();
                if (EnvelopeJson.TryGet(item, "Vector", out JsonElement v) && v.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement component in v.EnumerateArray()) vector.Add((float)EnvelopeJson.Score(component));
                }
                JsonNode? attributes = EnvelopeJson.TryGet(item, "Attributes", out JsonElement a) ? EnvelopeJson.Node(a) : null;
                _Elements.Add(new VectorElement(EnvelopeJson.String(item, "Element") ?? String.Empty, vector.ToArray(), attributes));
            }
        }

        /// <inheritdoc/>
        protected override void WriteBody(JsonObject obj)
        {
            obj["Dimensions"] = Dimensions;
            if (!String.IsNullOrEmpty(Quantization)) obj["Quantization"] = Quantization;
            if (M.HasValue) obj["M"] = M.Value;

            JsonArray elements = new JsonArray();
            foreach (VectorElement element in _Elements)
            {
                JsonArray vector = new JsonArray();
                foreach (float component in element.Vector) vector.Add(component);
                JsonObject e = new JsonObject { ["Element"] = element.Element, ["Vector"] = vector };
                if (element.Attributes != null) e["Attributes"] = element.Attributes.DeepClone();
                elements.Add(e);
            }
            obj["Value"] = elements;
        }

        #endregion
    }
}
