namespace PepperX.Sdk.Models
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Nodes;

    /// <summary>
    /// A stream: entries in id order, with consumer groups. Entry ids on write must increase.
    /// </summary>
    public class StreamValue : ValueEnvelope
    {
        #region Public-Members

        /// <inheritdoc/>
        public override ValueTypeEnum Type
        {
            get
            {
                return ValueTypeEnum.Stream;
            }
        }

        /// <summary>The stream's last id on read. Ignored on write.</summary>
        public string? LastId { get; set; } = null;

        /// <summary>Entries, oldest first.</summary>
        public List<StreamEntry> Entries
        {
            get
            {
                return _Entries;
            }
            set
            {
                _Entries = value ?? new List<StreamEntry>();
            }
        }

        /// <summary>Consumer groups.</summary>
        public List<StreamGroup> Groups
        {
            get
            {
                return _Groups;
            }
            set
            {
                _Groups = value ?? new List<StreamGroup>();
            }
        }

        #endregion

        #region Private-Members

        private List<StreamEntry> _Entries = new List<StreamEntry>();
        private List<StreamGroup> _Groups = new List<StreamGroup>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty stream.
        /// </summary>
        public StreamValue()
        {
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override void ReadBody(JsonElement json)
        {
            LastId = EnvelopeJson.String(json, "LastId");

            if (EnvelopeJson.TryGet(json, "Value", out JsonElement value) && value.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in value.EnumerateArray())
                {
                    List<string> fields = EnvelopeJson.TryGet(item, "Fields", out JsonElement f) ? EnvelopeJson.StringList(f) : new List<string>();
                    _Entries.Add(new StreamEntry(EnvelopeJson.String(item, "Id") ?? string.Empty, fields));
                }
            }

            if (EnvelopeJson.TryGet(json, "Groups", out JsonElement groups) && groups.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in groups.EnumerateArray())
                {
                    StreamGroup group = new StreamGroup(EnvelopeJson.String(item, "Name") ?? string.Empty, EnvelopeJson.String(item, "LastDeliveredId") ?? "0-0");
                    group.EntriesRead = EnvelopeJson.Long(item, "EntriesRead");
                    group.Pending = EnvelopeJson.Long(item, "Pending") ?? 0;
                    if (EnvelopeJson.TryGet(item, "Consumers", out JsonElement consumers)) group.Consumers = EnvelopeJson.StringList(consumers);
                    _Groups.Add(group);
                }
            }
        }

        /// <inheritdoc/>
        protected override void WriteBody(JsonObject obj)
        {
            JsonArray entries = new JsonArray();
            foreach (StreamEntry entry in _Entries)
            {
                entries.Add(new JsonObject { ["Id"] = entry.Id, ["Fields"] = EnvelopeJson.StringArray(entry.Fields) });
            }
            obj["Value"] = entries;

            if (_Groups.Count > 0)
            {
                JsonArray groups = new JsonArray();
                foreach (StreamGroup group in _Groups)
                {
                    JsonObject g = new JsonObject { ["Name"] = group.Name, ["LastDeliveredId"] = group.LastDeliveredId };
                    if (group.EntriesRead.HasValue) g["EntriesRead"] = group.EntriesRead.Value;
                    groups.Add(g);
                }
                obj["Groups"] = groups;
            }
        }

        #endregion
    }
}
