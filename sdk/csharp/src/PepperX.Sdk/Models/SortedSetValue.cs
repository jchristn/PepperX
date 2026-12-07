namespace PepperX.Sdk.Models
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Nodes;

    /// <summary>
    /// A sorted set: members with scores, ordered by score then member on read. A geospatial index reads as a
    /// sorted set whose scores are 52-bit geohashes.
    /// </summary>
    public class SortedSetValue : ValueEnvelope
    {
        #region Public-Members

        /// <inheritdoc/>
        public override ValueTypeEnum Type
        {
            get
            {
                return ValueTypeEnum.SortedSet;
            }
        }

        /// <summary>Members and scores.</summary>
        public List<SortedSetEntry> Entries
        {
            get
            {
                return _Entries;
            }
            set
            {
                _Entries = value ?? new List<SortedSetEntry>();
            }
        }

        #endregion

        #region Private-Members

        private List<SortedSetEntry> _Entries = new List<SortedSetEntry>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty sorted set.
        /// </summary>
        public SortedSetValue()
        {
        }

        /// <summary>
        /// Instantiate a sorted set from members and scores.
        /// </summary>
        /// <param name="scores">Member to score.</param>
        public SortedSetValue(IDictionary<string, double> scores)
        {
            if (scores != null)
            {
                foreach (KeyValuePair<string, double> score in scores) _Entries.Add(new SortedSetEntry(score.Key, score.Value));
            }
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override void ReadBody(JsonElement json)
        {
            if (!EnvelopeJson.TryGet(json, "Value", out JsonElement value) || value.ValueKind != JsonValueKind.Array) return;
            foreach (JsonElement item in value.EnumerateArray())
            {
                string member = EnvelopeJson.String(item, "Member") ?? string.Empty;
                double score = EnvelopeJson.TryGet(item, "Score", out JsonElement s) ? EnvelopeJson.Score(s) : 0;
                _Entries.Add(new SortedSetEntry(member, score));
            }
        }

        /// <inheritdoc/>
        protected override void WriteBody(JsonObject obj)
        {
            JsonArray array = new JsonArray();
            foreach (SortedSetEntry entry in _Entries)
            {
                array.Add(new JsonObject { ["Member"] = entry.Member, ["Score"] = EnvelopeJson.ScoreNode(entry.Score) });
            }
            obj["Value"] = array;
        }

        #endregion
    }
}
