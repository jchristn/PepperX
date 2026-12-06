namespace PepperX.Sdk.Models
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Nodes;

    /// <summary>
    /// A list: elements by position. Duplicates are allowed.
    /// </summary>
    public class ListValue : ValueEnvelope
    {
        #region Public-Members

        /// <inheritdoc/>
        public override ValueTypeEnum Type
        {
            get
            {
                return ValueTypeEnum.List;
            }
        }

        /// <summary>Elements, head first.</summary>
        public List<string> Items
        {
            get
            {
                return _Items;
            }
            set
            {
                _Items = value ?? new List<string>();
            }
        }

        #endregion

        #region Private-Members

        private List<string> _Items = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty list.
        /// </summary>
        public ListValue()
        {
        }

        /// <summary>
        /// Instantiate a list from elements.
        /// </summary>
        /// <param name="items">Elements, head first.</param>
        public ListValue(IEnumerable<string> items)
        {
            if (items != null) _Items.AddRange(items);
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override void ReadBody(JsonElement json)
        {
            if (EnvelopeJson.TryGet(json, "Value", out JsonElement value)) _Items = EnvelopeJson.StringList(value);
        }

        /// <inheritdoc/>
        protected override void WriteBody(JsonObject obj)
        {
            obj["Value"] = EnvelopeJson.StringArray(_Items);
        }

        #endregion
    }
}
