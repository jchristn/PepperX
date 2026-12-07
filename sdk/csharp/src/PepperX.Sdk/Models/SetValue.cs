namespace PepperX.Sdk.Models
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Nodes;

    /// <summary>
    /// A set: unique members, in member byte order on read. Duplicate members on write are refused.
    /// </summary>
    public class SetValue : ValueEnvelope
    {
        #region Public-Members

        /// <inheritdoc/>
        public override ValueTypeEnum Type
        {
            get
            {
                return ValueTypeEnum.Set;
            }
        }

        /// <summary>Members.</summary>
        public List<string> Members
        {
            get
            {
                return _Members;
            }
            set
            {
                _Members = value ?? new List<string>();
            }
        }

        #endregion

        #region Private-Members

        private List<string> _Members = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty set.
        /// </summary>
        public SetValue()
        {
        }

        /// <summary>
        /// Instantiate a set from members.
        /// </summary>
        /// <param name="members">Members.</param>
        public SetValue(IEnumerable<string> members)
        {
            if (members != null) _Members.AddRange(members);
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override void ReadBody(JsonElement json)
        {
            if (EnvelopeJson.TryGet(json, "Value", out JsonElement value)) _Members = EnvelopeJson.StringList(value);
        }

        /// <inheritdoc/>
        protected override void WriteBody(JsonObject obj)
        {
            obj["Value"] = EnvelopeJson.StringArray(_Members);
        }

        #endregion
    }
}
