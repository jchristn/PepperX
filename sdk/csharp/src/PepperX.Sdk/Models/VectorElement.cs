namespace PepperX.Sdk.Models
{
    using System;
    using System.Text.Json.Nodes;

    /// <summary>
    /// A vector set element: its name, vector, and optional JSON attributes. Vectors read back as the stored
    /// (quantized) values, so a <c>Q8</c> or <c>BIN</c> set reads back with quantization error.
    /// </summary>
    public class VectorElement
    {
        #region Public-Members

        /// <summary>The element name.</summary>
        public string Element { get; set; } = String.Empty;

        /// <summary>The vector.</summary>
        public float[] Vector
        {
            get
            {
                return _Vector;
            }
            set
            {
                _Vector = value ?? Array.Empty<float>();
            }
        }

        /// <summary>JSON attributes, or null.</summary>
        public JsonNode? Attributes { get; set; } = null;

        #endregion

        #region Private-Members

        private float[] _Vector = Array.Empty<float>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty element.
        /// </summary>
        public VectorElement()
        {
        }

        /// <summary>
        /// Instantiate an element.
        /// </summary>
        /// <param name="element">The element name.</param>
        /// <param name="vector">The vector.</param>
        /// <param name="attributes">JSON attributes, or null.</param>
        public VectorElement(string element, float[] vector, JsonNode? attributes = null)
        {
            Element = element ?? String.Empty;
            Vector = vector;
            Attributes = attributes;
        }

        #endregion
    }
}
