namespace PepperX.Sdk.Models
{
    using System.Text.Json;
    using System.Text.Json.Nodes;

    /// <summary>
    /// A JSON document (Redis JSON). The envelope carries the document itself, with key order and number formatting
    /// as stored.
    /// </summary>
    public class JsonDocumentValue : ValueEnvelope
    {
        #region Public-Members

        /// <inheritdoc/>
        public override ValueTypeEnum Type
        {
            get
            {
                return ValueTypeEnum.Json;
            }
        }

        /// <summary>The document, or null for a JSON null document.</summary>
        public JsonNode? Document { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty document.
        /// </summary>
        public JsonDocumentValue()
        {
        }

        /// <summary>
        /// Instantiate a document.
        /// </summary>
        /// <param name="document">The document.</param>
        public JsonDocumentValue(JsonNode? document)
        {
            Document = document;
        }

        /// <summary>
        /// Instantiate a document from any serializable object.
        /// </summary>
        /// <param name="document">The object to serialize as the document.</param>
        /// <returns>The envelope.</returns>
        public static JsonDocumentValue From(object? document)
        {
            return new JsonDocumentValue(JsonSerializer.SerializeToNode(document, SdkJson.Options));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Deserialize the document into a type.
        /// </summary>
        /// <typeparam name="T">Target type.</typeparam>
        /// <returns>The document as <typeparamref name="T"/>.</returns>
        public T? GetDocument<T>()
        {
            if (Document == null) return default;
            return Document.Deserialize<T>(SdkJson.Options);
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override void ReadBody(JsonElement json)
        {
            Document = json.TryGetProperty("Value", out JsonElement value) && value.ValueKind != JsonValueKind.Null ? EnvelopeJson.Node(value) : null;
        }

        /// <inheritdoc/>
        protected override void WriteBody(JsonObject obj)
        {
            obj["Value"] = Document == null ? null : Document.DeepClone();
        }

        #endregion
    }
}
